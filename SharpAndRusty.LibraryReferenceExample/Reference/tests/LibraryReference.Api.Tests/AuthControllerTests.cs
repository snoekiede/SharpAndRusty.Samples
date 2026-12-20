using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class AuthControllerTests
{
    private readonly Mock<ILibraryRepository> _repo = new();
    private readonly Mock<IRsaPasswordCipher> _cipher = new();
    private readonly Mock<IJwtTokenService> _jwt = new();
    private readonly AuthController _controller;

    public AuthControllerTests()
    {
        var service = new AuthService(_repo.Object, _cipher.Object, _jwt.Object, NullLogger<AuthService>.Instance);
        _controller = new AuthController(service);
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
    public async Task SetupInitialLibrarian_EncryptsPasswordWithRsaAndReturns201()
    {
        var now = DateTimeOffset.UtcNow;
        _cipher.Setup(c => c.Encrypt("Secret123")).Returns("RSA_CIPHERTEXT");
        _repo.Setup(r => r.CreateInitialLibrarianAsync("Ada Lovelace", "ada@library.local", "RSA_CIPHERTEXT", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<User, Error>.Ok(new User
            {
                Id = 1,
                FullName = "Ada Lovelace",
                Email = "ada@library.local",
                EncryptedPassword = "RSA_CIPHERTEXT",
                Role = UserRole.Librarian,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            }));
        _jwt.Setup(j => j.GenerateToken(It.IsAny<User>())).Returns("jwt-token");

        var result = await _controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("Ada Lovelace", "ada@library.local", "Secret123"),
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(result);
        var auth = Assert.IsType<AuthResponse>(created.Value);
        Assert.Equal("jwt-token", auth.Token);
        Assert.Equal("Librarian", auth.User.Role);
        _cipher.Verify(c => c.Encrypt("Secret123"), Times.Once);
    }

    [Fact]
    public async Task SetupInitialLibrarian_WithInvalidInputs_AccumulatesAllValidationErrors()
    {
        var result = await _controller.SetupInitialLibrarian(
            new SetupLibrarianRequest("", "not-email", "123"),
            CancellationToken.None);

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        var problem = Assert.IsType<ValidationProblemDetails>(badRequest.Value);
        var messages = problem.Errors.SelectMany(e => e.Value).ToList();
        Assert.Contains(messages, m => m.Contains("full name is required", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(messages, m => m.Contains("valid email", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(messages, m => m.Contains("at least 6 characters", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_WithValidRsaPassword_ReturnsOkWithToken()
    {
        var now = DateTimeOffset.UtcNow;
        var user = new User
        {
            Id = 5,
            FullName = "Reader One",
            Email = "reader@example.com",
            EncryptedPassword = "RSA_CIPHERTEXT",
            Role = UserRole.Reader,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _cipher.Setup(c => c.Verify("Secret123", "RSA_CIPHERTEXT")).Returns(true);
        _jwt.Setup(j => j.GenerateToken(user)).Returns("reader-jwt");

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var auth = Assert.IsType<AuthResponse>(ok.Value);
        Assert.Equal("reader-jwt", auth.Token);
    }

    [Fact]
    public async Task Login_WithWrongPassword_Returns401Unauthorized()
    {
        var user = new User { Id = 5, Email = "reader@example.com", EncryptedPassword = "RSA_CIPHERTEXT", IsActive = true };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _cipher.Setup(c => c.Verify("WrongPass", "RSA_CIPHERTEXT")).Returns(false);

        var result = await _controller.Login(new LoginRequest("reader@example.com", "WrongPass"), CancellationToken.None);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task Login_WhenUserDeactivated_Returns403Forbidden()
    {
        var user = new User { Id = 5, Email = "reader@example.com", EncryptedPassword = "RSA_CIPHERTEXT", IsActive = false };
        _repo.Setup(r => r.FindUserByEmailAsync("reader@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(user)));
        _cipher.Setup(c => c.Verify("Secret123", "RSA_CIPHERTEXT")).Returns(true);

        var result = await _controller.Login(new LoginRequest("reader@example.com", "Secret123"), CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, obj.StatusCode);
    }

    [Fact]
    public void RsaPasswordCipher_RoundTripsAndRejectsWrongPassword()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"rsa-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new ConfigurationBuilder().Build();
            var env = new Mock<IHostEnvironment>();
            env.SetupGet(e => e.ContentRootPath).Returns(tempDir);

            using var cipher = new RsaPasswordCipher(config, env.Object);
            var encrypted = cipher.Encrypt("MySuperSecret!");

            Assert.NotEqual("MySuperSecret!", encrypted);
            Assert.True(cipher.Verify("MySuperSecret!", encrypted));
            Assert.False(cipher.Verify("WrongPassword!", encrypted));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
