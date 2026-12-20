using System.Net;
using System.Net.Http.Json;
using System.Text;
using Esox.SharpAndRusty.AspNetCore;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class ModelBindingHttpTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private readonly Mock<IAuthService> _auth = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AuthController).Assembly.FullName,
            EnvironmentName = "Development"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSharpAndRusty();
        builder.Services.AddLibraryControllers();
        builder.Services.AddSingleton(_auth.Object);
        builder.Services.AddAuthorization();
        _app = builder.Build();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("{\"email\":123,\"password\":\"secret\"}")]
    public async Task Login_InvalidBody_ReturnsProblemDetailsWithoutCallingService(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync("/auth/login", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.NotEmpty(problem.Errors);
        _auth.Verify(a => a.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Login_UsableBodyWithMissingFields_UsesApplicationValidation()
    {
        using var content = new StringContent("{\"email\":\"\"}", Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync("/auth/login", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        var messages = problem.Errors.SelectMany(pair => pair.Value).ToArray();
        Assert.Contains(messages, message => message.Contains("email is required"));
        Assert.Contains(messages, message => message.Contains("password is required"));
        _auth.Verify(a => a.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
