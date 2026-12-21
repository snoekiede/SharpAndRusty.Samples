using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class AuthServiceResultTests
{
    [Fact]
    public async Task Registration_PropagatesStatusFailureAndRejectsMissingLibrarian()
    {
        using var source = new CancellationTokenSource();
        var repository = new Mock<ILibraryRepository>(MockBehavior.Strict);
        var failure = Error.New("Status unavailable", ErrorKind.Other).WithMetadata("source", "repository");
        repository.SetupSequence(r => r.HasAnyLibrarianAsync(source.Token))
            .ReturnsAsync(Result<bool, Error>.Err(failure))
            .ReturnsAsync(Result<bool, Error>.Ok(false));
        var hasher = new Mock<IPasswordHasher<User>>(MockBehavior.Strict);
        var service = new AuthService(repository.Object, hasher.Object, Mock.Of<IJwtTokenService>(),
            Options.Create(new SetupOptions()), NullLogger<AuthService>.Instance);

        var failed = await service.RegisterReaderAsync("Reader", "reader@example.com", "secret", source.Token);
        Assert.True(failed.TryGetError(out var actualError));
        Assert.Same(failure, actualError);
        Assert.True(actualError.TryGetMetadata("source", out var sourceMetadata));
        Assert.Equal("repository", sourceMetadata);

        var missing = await service.RegisterReaderAsync("Reader", "reader@example.com", "secret", source.Token);
        Assert.True(missing.TryGetError(out var missingError));
        Assert.Equal(ErrorKind.InvalidOperation, missingError.Kind);
        Assert.Equal("An initial librarian must be created before readers can register", missingError.Message);
        repository.Verify(r => r.HasAnyLibrarianAsync(source.Token), Times.Exactly(2));
        repository.VerifyNoOtherCalls();
        hasher.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Login_DistinguishesRepositoryFailureFromMissingUser()
    {
        using var source = new CancellationTokenSource();
        var repository = new Mock<ILibraryRepository>(MockBehavior.Strict);
        var failure = Error.New("Lookup failed", ErrorKind.Other).WithMetadata("source", "repository");
        repository.SetupSequence(r => r.FindUserByEmailAsync("reader@example.com", source.Token))
            .ReturnsAsync(Result<Option<User>, Error>.Err(failure))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.None()));
        var hasher = new Mock<IPasswordHasher<User>>(MockBehavior.Strict);
        hasher.Setup(h => h.HashPassword(It.IsAny<User>(), "secret")).Returns("dummy-hash");
        var tokens = new Mock<IJwtTokenService>(MockBehavior.Strict);
        var service = new AuthService(repository.Object, hasher.Object, tokens.Object,
            Options.Create(new SetupOptions()), NullLogger<AuthService>.Instance);

        var failed = await service.LoginAsync("reader@example.com", "secret", source.Token);
        Assert.True(failed.TryGetError(out var actualError));
        Assert.Same(failure, actualError);
        hasher.VerifyNoOtherCalls();

        var missing = await service.LoginAsync("reader@example.com", "secret", source.Token);
        Assert.True(missing.TryGetError(out var missingError));
        Assert.Equal(ErrorKind.PermissionDenied, missingError.Kind);
        Assert.Equal("Invalid email or password", missingError.Message);
        Assert.True(missingError.TryGetMetadata("reason", out var reason));
        Assert.Equal("invalid_credentials", reason);
        hasher.Verify(h => h.HashPassword(It.IsAny<User>(), "secret"), Times.Once);
        tokens.VerifyNoOtherCalls();
    }
}
