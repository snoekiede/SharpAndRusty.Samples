using System.Reflection;
using System.Text;
using Esox.SharpAndRusty.AspNetCore;
using LibraryReference.Api.Data;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// PostgreSQL via .NET Aspire + EF Core
builder.AddNpgsqlDbContext<LibraryDbContext>("librarydb");

// Esox.SharpAndRusty.AspNetCore integration (Option<T> binding, converters, ProblemDetails)
builder.Services.AddSharpAndRusty();

builder.Services.AddLibraryControllers();
builder.Services.AddSingleton(TimeProvider.System);

// Security: one-way password hashing (Identity's PasswordHasher, without the full Identity stack) + JWT Bearer authentication
builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<IJwtTokenService, JwtTokenService>();

// Single source of truth for JWT settings: bound once, validated at startup (the app fails fast if the key is missing).
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

// The anonymous setup endpoint needs a bootstrap secret everywhere except Development.
builder.Services.AddOptions<SetupOptions>()
    .BindConfiguration(SetupOptions.SectionName)
    .Validate(
        o => builder.Environment.IsDevelopment() || !string.IsNullOrWhiteSpace(o.BootstrapSecret),
        "Setup:BootstrapSecret must be configured outside Development.")
    .ValidateOnStart();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey))
        };

        // A valid signature isn't enough: re-check the account (active, exists, same role) on every request.
        // Emit uniform RFC 7807 ProblemDetails for all 401/403 responses across the API.
        bearer.Events = new JwtBearerEvents
        {
            OnTokenValidated = JwtAccountValidator.ValidateAsync,
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Authentication required")
                    .ExecuteAsync(context.HttpContext);
            },
            OnForbidden = async context =>
            {
                await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Access forbidden")
                    .ExecuteAsync(context.HttpContext);
            }
        };
    });

builder.Services.AddAuthorization();

// Domain-scoped repositories + composite ILibraryRepository facade
builder.Services.AddScoped<IBookRepository, EfBookRepository>();
builder.Services.AddScoped<IUserRepository, EfUserRepository>();
builder.Services.AddScoped<ILoanRepository, EfLoanRepository>();
builder.Services.AddScoped<IReminderRepository, EfReminderRepository>();
builder.Services.AddScoped<ILibraryRepository>(sp => new EfLibraryRepository(
    sp.GetRequiredService<IBookRepository>(),
    sp.GetRequiredService<IUserRepository>(),
    sp.GetRequiredService<ILoanRepository>(),
    sp.GetRequiredService<IReminderRepository>()));

// Application services
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IBookService, BookService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IReminderService, ReminderService>();

var allowedCorsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (allowedCorsOrigins.Length > 0)
        {
            policy.WithOrigins(allowedCorsOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
        else if (builder.Environment.IsDevelopment())
        {
            policy.AllowAnyOrigin()
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
    });
});

// Swagger / OpenAPI with JWT Bearer Authorize button
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Library API (SharpAndRusty Reference)",
        Version = "v1",
        Description = "Role-based .NET + Aspire Library API powered by the Esox.SharpAndRusty ecosystem."
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Paste the JWT token returned from /auth/setup, /auth/register, or /auth/login."
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

var app = builder.Build();

// Global RFC 7807 ProblemDetails exception handling from Esox.SharpAndRusty.AspNetCore
if (app.Environment.IsDevelopment())
{
    app.UseResultMiddlewareDevelopment();
}
else
{
    app.UseResultMiddlewareProduction();
}

if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Library API v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseCors("Frontend");

app.UseAuthentication();
app.UseAuthorization();

app.MapDefaultEndpoints();
app.MapControllers();

// Fail fast on missing/invalid JWT configuration before touching the database.
_ = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

await app.MigrateDatabaseAsync();

app.Run();

/// <summary>Exposes the application entry point to integration test hosts.</summary>
public partial class Program;
