using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class AuthControllerTests
{
    private readonly Mock<ILibraryRepository> _repo = new();
    private readonly Mock<IPasswordHasher<User>> _hasher = new();
    private readonly Mock<IJwtTokenService> _jwt = new();
    private readonly AuthController _controller;

    public AuthControllerTests() : this(bootstrapSecret: null)
    {
    }

    private AuthControllerTests(string? bootstrapSecret)
    {
        _controller = CreateController(bootstrapSecret);
    }

    private AuthController CreateController(string? bootstrapSecret)
    {
        var options = Options.Create(new SetupOptions { BootstrapSecret = bootstrapSecret });
        var service = new AuthService(_repo.Object, _hasher.Object, _jwt.Object, options, NullLogger<AuthService>.Instance);
        return new AuthController(service);
    }

    [Fact]
    public async Task SetupInitialLibrarian_WhenSecretConfiguredAndMissing_Returns401WithoutTouchingRepository()
    {
        var controller = CreateController("s3cret");

        var result = await controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("Ada Lovelace", "ada@library.local", "Secret123"),
            null,
            CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
        _repo.Verify(r => r.CreateInitialLibrarianAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetupInitialLibrarian_WhenSecretConfiguredAndWrong_Returns401()
    {
        var controller = CreateController("s3cret");

        var result = await controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("Ada Lovelace", "ada@library.local", "Secret123"),
            "wrong",
            CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task SetupInitialLibrarian_WhenSecretMatches_Returns201()
    {
        var now = DateTimeOffset.UtcNow;
        _hasher.Setup(h => h.HashPassword(It.IsAny<User>(), "Secret123")).Returns("HASHED");
        _repo.Setup(r => r.CreateInitialLibrarianAsync("Ada Lovelace", "ada@library.local", "HASHED", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<User, Error>.Ok(new User
            {
                Id = 1,
                FullName = "Ada Lovelace",
                Email = "ada@library.local",
                PasswordHash = "HASHED",
                Role = UserRole.Librarian,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            }));
        _jwt.Setup(j => j.GenerateToken(It.IsAny<User>())).Returns("jwt-token");
        var controller = CreateController("s3cret");

        var result = await controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("Ada Lovelace", "ada@library.local", "Secret123"),
            "s3cret",
            CancellationToken.None);

        Assert.IsType<CreatedResult>(result);
    }

    [Fact]
    public async Task GetStatus_WhenNoLibrarianExists_ReturnsInitializedFalse()
    {
        _repo.Setup(r => r.HasAnyLibrarianAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool, Error>.Ok(false));

        var result = await _controller.GetStatus(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var status = Assert.IsType<AuthStatusResponse>(ok.Value);
        Assert.False(status.Initialized);
    }

    [Fact]
    public async Task SetupInitialLibrarian_HashesPasswordAndReturns201()
    {
        var now = DateTimeOffset.UtcNow;
        _hasher.Setup(h => h.HashPassword(It.IsAny<User>(), "Secret123")).Returns("HASHED");
        _repo.Setup(r => r.CreateInitialLibrarianAsync("Ada Lovelace", "ada@library.local", "HASHED", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<User, Error>.Ok(new User
            {
                Id = 1,
                FullName = "Ada Lovelace",
                Email = "ada@library.local",
                PasswordHash = "HASHED",
                Role = UserRole.Librarian,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            }));
        _jwt.Setup(j => j.GenerateToken(It.IsAny<User>())).Returns("jwt-token");

        var result = await _controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("Ada Lovelace", "ada@library.local", "Secret123"),
            null,
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(result);
        var auth = Assert.IsType<AuthResponse>(created.Value);
        Assert.Equal("jwt-token", auth.Token);
        Assert.Equal("Librarian", auth.User.Role);
        _hasher.Verify(h => h.HashPassword(It.IsAny<User>(), "Secret123"), Times.Once);
    }

    [Fact]
    public async Task SetupInitialLibrarian_WithInvalidInputs_AccumulatesAllValidationErrors()
    {
        var result = await _controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("", "not-email", "123"),
            null,
            CancellationToken.None);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var problem = Assert.IsType<ValidationProblemDetails>(badRequest.Value);
        var messages = problem.Errors.SelectMany(e => e.Value).ToList();
        Assert.Contains(messages, m => m.Contains("full name is required", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(messages, m => m.Contains("valid email", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(messages, m => m.Contains("at least 6 characters", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_WithValidPassword_ReturnsOkWithToken()
    {
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Id = 5,
            FullName = "Reader One",
            Email = "reader@example.com",
            PasswordHash = "HASHED",
            Role = UserRole.Reader,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "HASHED", "Secret123")).Returns(PasswordVerificationResult.Success);
        _jwt.Setup(j => j.GenerateToken(user)).Returns("reader-jwt");

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var auth = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal("reader-jwt", auth.Token);
    }

    [Fact]
    public async Task Login_PreservesWhitespaceWhenVerifyingPassword()
    {
        var user = new User { Id = 5, Email = "reader@example.com", PasswordHash = "HASHED", IsActive = true };
        _repo.Setup(r => r.FindUserByEmailAsync(user.Email, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "HASHED", "  Secret123  ")).Returns(PasswordVerificationResult.Success);
        _jwt.Setup(j => j.GenerateToken(user)).Returns("jwt");

        var result = await _controller.Login(new LoginRequest(user.Email, "  Secret123  "), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        _hasher.Verify(h => h.VerifyHashedPassword(user, "HASHED", "  Secret123  "), Times.Once);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401Unauthorized()
    {
        var user = new User { Id = 5, Email = "reader@example.com", PasswordHash = "HASHED", IsActive = true };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "HASHED", "WrongPass")).Returns(PasswordVerificationResult.Failed);

        var result = await _controller.Login(new LoginRequest("reader@example.com", "WrongPass"), CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task Login_WhenUserDeactivated_Returns403Forbidden()
    {
        var user = new User { Id = 5, Email = "reader@example.com", PasswordHash = "HASHED", IsActive = false };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "HASHED", "Secret123")).Returns(PasswordVerificationResult.Success);

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, obj.StatusCode);
    }

    [Fact]
    public async Task Login_WithUnknownEmail_Returns401Unauthorized()
    {
        _repo.Setup(r => r.FindUserByEmailAsync("nobody@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.None()));

        var result = await _controller.Login(new LoginRequest("nobody@example.com", "Secret123"), CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
        _hasher.Verify(h => h.VerifyHashedPassword(It.IsAny<User>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Login_WhenRehashNeeded_PersistsUpgradedHashAndSucceeds()
    {
        var user = new User { Id = 5, Email = "reader@example.com", PasswordHash = "OLD", IsActive = true };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "OLD", "Secret123")).Returns(PasswordVerificationResult.SuccessRehashNeeded);
        _hasher.Setup(h => h.HashPassword(user, "Secret123")).Returns("NEW");
        _repo.Setup(r => r.UpdateUserPasswordHashAsync(5, "NEW", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _jwt.Setup(j => j.GenerateToken(user)).Returns("reader-jwt");

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        _repo.Verify(r => r.UpdateUserPasswordHashAsync(5, "NEW", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Login_WhenRehashPersistenceFails_StillSucceeds()
    {
        var user = new User { Id = 5, Email = "reader@example.com", PasswordHash = "OLD", IsActive = true };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _hasher.Setup(h => h.VerifyHashedPassword(user, "OLD", "Secret123")).Returns(PasswordVerificationResult.SuccessRehashNeeded);
        _hasher.Setup(h => h.HashPassword(user, "Secret123")).Returns("NEW");
        _repo.Setup(r => r.UpdateUserPasswordHashAsync(5, "NEW", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Err(Error.New("db down", ErrorKind.Other)));
        _jwt.Setup(j => j.GenerateToken(user)).Returns("reader-jwt");

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
    }

    [Fact]
    public void PasswordHasher_HashesWithoutStoringPlaintextAndRejectsWrongPassword()
    {
        var hasher = new PasswordHasher<User>();
        var user = new User { Email = "reader@example.com" };

        var hash = hasher.HashPassword(user, "MySuperSecret!");

        Assert.NotEqual("MySuperSecret!", hash);
        Assert.NotEqual(hash, hasher.HashPassword(user, "MySuperSecret!")); // per-hash random salt
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(user, hash, "MySuperSecret!"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, hash, "WrongPassword!"));
    }
}
