using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class JwtAccountValidatorTests
{
    [Fact]
    public async Task ActiveUserWithMatchingRole_IsAccepted()
    {
        var context = await ValidateAsync(Found(new User { Id = 1, Role = UserRole.Librarian, IsActive = true }), Principal("1", "Librarian"));

        Assert.Null(context.Result?.Failure);
    }

    [Fact]
    public async Task DeactivatedUser_IsRejected()
    {
        var context = await ValidateAsync(Found(new User { Id = 1, Role = UserRole.Librarian, IsActive = false }), Principal("1", "Librarian"));

        Assert.NotNull(context.Result?.Failure);
    }

    [Fact]
    public async Task MissingOrDeletedUser_IsRejected()
    {
        var context = await ValidateAsync(Result<Option<User>, Error>.Ok(new Option<User>.None()), Principal("1", "Reader"));

        Assert.NotNull(context.Result?.Failure);
    }

    [Fact]
    public async Task RoleChangedSinceIssuance_IsRejected()
    {
        var context = await ValidateAsync(Found(new User { Id = 1, Role = UserRole.Reader, IsActive = true }), Principal("1", "Librarian"));

        Assert.NotNull(context.Result?.Failure);
    }

    [Fact]
    public async Task RepositoryFailure_FailsClosed()
    {
        var failure = Result<Option<User>, Error>.Err(Error.New("db down", ErrorKind.InvalidOperation));

        var context = await ValidateAsync(failure, Principal("1", "Reader"));

        Assert.NotNull(context.Result?.Failure);
    }

    [Fact]
    public async Task TokenWithoutUserIdClaim_IsRejected()
    {
        var context = await ValidateAsync(Found(new User { Id = 1, IsActive = true }), new ClaimsPrincipal(new ClaimsIdentity("test")));

        Assert.NotNull(context.Result?.Failure);
    }

    private static Result<Option<User>, Error> Found(User user) =>
        Result<Option<User>, Error>.Ok(new Option<User>.Some(user));

    private static ClaimsPrincipal Principal(string id, string role) =>
        new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, role)],
            "test"));

    private static async Task<TokenValidatedContext> ValidateAsync(Result<Option<User>, Error> lookup, ClaimsPrincipal principal)
    {
        var repository = new Mock<ILibraryRepository>();
        repository
            .Setup(r => r.FindUserByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(lookup);

        var services = new ServiceCollection()
            .AddSingleton(repository.Object)
            .AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance)
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext { RequestServices = services };
        var scheme = new AuthenticationScheme("Bearer", null, typeof(JwtBearerHandler));
        var context = new TokenValidatedContext(httpContext, scheme, new JwtBearerOptions())
        {
            Principal = principal
        };

        await JwtAccountValidator.ValidateAsync(context);
        return context;
    }
}
