using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Esox.SharpAndRusty.AspNetCore;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class LoanReturnHttpTests : IAsyncLifetime
{
    private readonly Mock<ILibraryRepository> _repository = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client = new();

    public LoanReturnHttpTests()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AuthController).Assembly.FullName,
            EnvironmentName = "Development"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSharpAndRusty();
        builder.Services.AddLibraryControllers();
        builder.Services.AddSingleton(_repository.Object);
        builder.Services.AddScoped<IBookService, BookService>();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
        builder.Services.AddAuthorization();
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
    }

    public async Task InitializeAsync()
    {
        await _app.StartAsync();
        _client.BaseAddress = new Uri(_app.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("Reader", 2, false)]
    [InlineData("Librarian", 9, true)]
    public async Task Return_UsesPrincipalAndRole(string role, int userId, bool isLibrarian)
    {
        _repository.Setup(s => s.ReturnLoanAsync(17, userId, isLibrarian, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BorrowedBook, Error>.Ok(new BorrowedBook { Id = 17, BookId = 3, UserId = 2, ReturnedByUserId = userId, ReturnedAt = DateTimeOffset.UtcNow }));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/loans/17/return?actingUserId=999&isLibrarian=true");
        request.Headers.Add("X-Test-User", userId.ToString());
        request.Headers.Add("X-Test-Role", role);

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = await response.Content.ReadFromJsonAsync<ReturnRecordResponse>();
        Assert.NotNull(returned);
        Assert.Equal(17, returned.Id);
        Assert.Equal(2, returned.UserId);
        Assert.Equal(userId, returned.ReturnedByUserId);
        _repository.Verify(s => s.ReturnLoanAsync(17, userId, isLibrarian, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("Visitor", HttpStatusCode.Forbidden)]
    public async Task Return_RequiresReaderOrLibrarian(string? role, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/loans/17/return");
        if (role is not null)
        {
            request.Headers.Add("X-Test-User", "2");
            request.Headers.Add("X-Test-Role", role);
        }
        using var response = await _client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        _repository.Verify(s => s.ReturnLoanAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ErrorKind.NotFound, "Loan not found", HttpStatusCode.NotFound)]
    [InlineData(ErrorKind.AlreadyExists, "Loan has already been returned", HttpStatusCode.Conflict)]
    public async Task Return_DomainErrorsMapToHttp(ErrorKind kind, string message, HttpStatusCode status)
    {
        _repository.Setup(s => s.ReturnLoanAsync(17, 2, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BorrowedBook, Error>.Err(Error.New(message, kind)));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/loans/17/return");
        request.Headers.Add("X-Test-User", "2");
        request.Headers.Add("X-Test-Role", "Reader");
        using var response = await _client.SendAsync(request);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal((int)status, problem.Status);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("not-a-number", "application/problem+json")]
    [InlineData("0", "application/problem+json")]
    public async Task Return_InvalidLoanId_ReturnsBadRequestWithoutRepositoryCall(string loanId, string mediaType)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/loans/{loanId}/return");
        request.Headers.Add("X-Test-User", "2");
        request.Headers.Add("X-Test-Role", "Reader");
        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        _repository.Verify(r => r.ReturnLoanAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("/books/return", "Reader", HttpStatusCode.MethodNotAllowed)]
    [InlineData("/books/3/return-for/2", "Librarian", HttpStatusCode.NotFound)]
    public async Task OldReturnRoutes_AreNotAvailable(string path, string role, HttpStatusCode status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("X-Test-User", "2");
        request.Headers.Add("X-Test-Role", role);
        request.Content = JsonContent.Create(new { bookId = 3 });
        using var response = await _client.SendAsync(request);
        Assert.Equal(status, response.StatusCode);
        _repository.Verify(r => r.ReturnLoanAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var user) ||
                !Request.Headers.TryGetValue("X-Test-Role", out var role))
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user.ToString()), new Claim(ClaimTypes.Role, role.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
