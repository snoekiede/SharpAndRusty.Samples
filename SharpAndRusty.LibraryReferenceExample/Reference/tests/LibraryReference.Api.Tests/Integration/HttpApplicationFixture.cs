using LibraryReference.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace LibraryReference.Api.Tests.Integration;

/// <summary>Hosts the real application against a database created in the disposable test container.</summary>
public sealed class HttpApplicationFixture(PostgresFixture postgres) : IAsyncDisposable
{
    public const string BootstrapSecret = "http-integration-bootstrap-only";

    private readonly string _databaseName = $"http_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program>? _factory;
    private string? _connectionString;
    private HttpClient? _client;
    private bool _databaseCreated;

    public HttpClient Client => _client ?? throw new InvalidOperationException("The application has not started.");
    internal string DatabaseName => _databaseName;

    public async Task StartAsync(DateTimeOffset? fixedTime = null, bool invalidSigningKey = false)
    {
        if (_databaseCreated)
            throw new InvalidOperationException("The application has already been started.");

        await using var containerContext = postgres.CreateContext();
        var containerConnection = containerContext.Database.GetConnectionString()
            ?? throw new InvalidOperationException("The test container has no connection string.");
        var connection = new NpgsqlConnectionStringBuilder(containerConnection)
        {
            Database = _databaseName,
            Pooling = false
        };
        _connectionString = connection.ConnectionString;

        await ExecuteDatabaseCommandAsync(containerContext, "CREATE DATABASE");
        _databaseCreated = true;

        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:librarydb"] = _connectionString,
                ["Aspire:Npgsql:EntityFrameworkCore:PostgreSQL:ConnectionString"] = _connectionString,
                ["Aspire:Npgsql:EntityFrameworkCore:PostgreSQL:LibraryDbContext:ConnectionString"] = _connectionString,
                ["Jwt:SigningKey"] = invalidSigningKey ? "invalid" : $"http-test-{Guid.NewGuid():N}-{Guid.NewGuid():N}",
                ["Jwt:Issuer"] = "HttpIntegrationTests",
                ["Jwt:Audience"] = "HttpIntegrationTests",
                ["Setup:BootstrapSecret"] = BootstrapSecret
            };
            _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                foreach (var setting in settings)
                    builder.UseSetting(setting.Key, setting.Value);
                builder.ConfigureAppConfiguration((_, configuration) =>
                {
                    configuration.Sources.Clear();
                    configuration.AddInMemoryCollection(settings);
                });
                if (fixedTime is { } time)
                {
                    builder.ConfigureServices(services =>
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton<TimeProvider>(new FixedTimeProvider(time));
                    });
                }
            });
            _client = _factory.CreateClient();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public LibraryDbContext CreateContext()
    {
        var connectionString = _connectionString ?? throw new InvalidOperationException("The application has not started.");
        var options = new DbContextOptionsBuilder<LibraryDbContext>().UseNpgsql(connectionString).Options;
        return new LibraryDbContext(options);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        _client = null;
        var factory = _factory;
        _factory = null;
        try
        {
            if (factory is not null)
                await factory.DisposeAsync();
        }
        finally
        {
            if (_databaseCreated)
            {
                await using var containerContext = postgres.CreateContext();
                await ExecuteDatabaseCommandAsync(containerContext, "DROP DATABASE");
                _databaseCreated = false;
            }
        }
    }

    private async Task ExecuteDatabaseCommandAsync(LibraryDbContext containerContext, string operation)
    {
        await containerContext.Database.OpenConnectionAsync();
        await using var command = containerContext.Database.GetDbConnection().CreateCommand();
        using var commandBuilder = new NpgsqlCommandBuilder();
        command.CommandText = $"{operation} {commandBuilder.QuoteIdentifier(_databaseName)}";
        await command.ExecuteNonQueryAsync();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
