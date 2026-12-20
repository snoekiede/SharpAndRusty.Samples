using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;
using System.Text;

namespace LibraryReference.Api.Services;

public sealed class AuthService(
    ILibraryRepository repository,
    IPasswordHasher<User> passwordHasher,
    IJwtTokenService jwtTokenService,
    IOptions<SetupOptions> setupOptions,
    ILogger<AuthService> logger) : IAuthService
{
    public async Task<Result<AuthStatusResponse, Error>> GetStatusAsync(CancellationToken ct = default)
    {
        return await repository.HasAnyLibrarianAsync(ct)
            .MapAsync(initialized => new AuthStatusResponse(initialized), ct);
    }

    public async Task<Result<AuthResponse, Error>> SetupInitialLibrarianAsync(
        string fullName,
        string email,
        string password,
        string? bootstrapSecret,
        CancellationToken ct = default)
    {
        if (!IsBootstrapSecretValid(bootstrapSecret))
        {
            logger.LogWarning("Initial setup rejected: missing or invalid bootstrap secret");
            return Result<AuthResponse, Error>.Err(
                Error.New("A valid setup secret is required", ErrorKind.PermissionDenied)
                    .WithMetadata("reason", "invalid_setup_secret"));
        }

        var passwordHash = HashPassword(fullName, email, password);
        var created = await repository.CreateInitialLibrarianAsync(fullName, email, passwordHash, ct);

        return created
            .Inspect(user => logger.LogInformation("Initial librarian created: {UserId} ({Email})", user.Id, user.Email))
            .Map(user => new AuthResponse(jwtTokenService.GenerateToken(user), UserResponse.FromEntity(user)));
    }

    // When no secret is configured (allowed only in Development; startup validation enforces it elsewhere) setup is open.
    private bool IsBootstrapSecretValid(string? provided)
    {
        var expected = setupOptions.Value.BootstrapSecret;
        if (string.IsNullOrEmpty(expected))
        {
            return true;
        }

        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        // Hash both sides so the comparison is fixed-length and constant-time regardless of input length.
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(expectedHash, providedHash);
    }

    public async Task<Result<AuthResponse, Error>> RegisterReaderAsync(
        string fullName,
        string email,
        string password,
        CancellationToken ct = default)
    {
        var statusResult = await repository.HasAnyLibrarianAsync(ct);
        if (statusResult.TryGetError(out var statusErr))
        {
            return Result<AuthResponse, Error>.Err(statusErr);
        }

        if (!statusResult.UnwrapOr(false))
        {
            return Result<AuthResponse, Error>.Err(
                Error.New("An initial librarian must be created before readers can register", ErrorKind.InvalidOperation));
        }

        var passwordHash = HashPassword(fullName, email, password);
        var created = await repository.CreateUserAsync(fullName, email, passwordHash, UserRole.Reader, ct);

        return created
            .Inspect(user => logger.LogInformation("Reader registered: {UserId} ({Email})", user.Id, user.Email))
            .Map(user => new AuthResponse(jwtTokenService.GenerateToken(user), UserResponse.FromEntity(user)));
    }

    public async Task<Result<AuthResponse, Error>> LoginAsync(
        string email,
        string password,
        CancellationToken ct = default)
    {
        var found = await repository.FindUserByEmailAsync(email, ct);
        if (found.TryGetError(out var findErr))
        {
            return Result<AuthResponse, Error>.Err(findErr);
        }

        if (found.UnwrapOr(new Option<User>.None()) is not Option<User>.Some(var user))
        {
            // Hash anyway so the response time doesn't reveal whether the email is registered.
            passwordHasher.HashPassword(DummyUser, password);
            return InvalidCredentials();
        }

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            return InvalidCredentials();
        }

        if (!user.IsActive)
        {
            return Result<AuthResponse, Error>.Err(Error.New("Your account has been deactivated by a librarian", ErrorKind.PermissionDenied));
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            await UpgradePasswordHashAsync(user, password, ct);
        }

        var token = jwtTokenService.GenerateToken(user);
        return Result<AuthResponse, Error>.Ok(new AuthResponse(token, UserResponse.FromEntity(user)));
    }

    // The hash is upgraded opportunistically; a failure here must never block a valid login.
    private async Task UpgradePasswordHashAsync(User user, string password, CancellationToken ct)
    {
        var upgraded = await repository.UpdateUserPasswordHashAsync(user.Id, passwordHasher.HashPassword(user, password), ct);
        if (upgraded.TryGetError(out var upgradeErr))
        {
            logger.LogWarning("Unable to upgrade password hash for user {UserId}: {Error}", user.Id, upgradeErr.GetFullMessage());
            return;
        }

        logger.LogInformation("Password hash upgraded for user {UserId}", user.Id);
    }

    private string HashPassword(string fullName, string email, string password) =>
        passwordHasher.HashPassword(new User { FullName = fullName, Email = email }, password);

    private static readonly User DummyUser = new() { FullName = string.Empty, Email = string.Empty };

    private static Result<AuthResponse, Error> InvalidCredentials() =>
        Result<AuthResponse, Error>.Err(
            Error.New("Invalid email or password", ErrorKind.PermissionDenied)
                .WithMetadata("reason", "invalid_credentials"));

    public async Task<Result<UserResponse, Error>> GetCurrentUserAsync(int userId, CancellationToken ct = default)
    {
        var found = await repository.FindUserByIdAsync(userId, ct);
        return found.Bind(option => option switch
        {
            Option<User>.Some(var user) when user.IsActive => Result<UserResponse, Error>.Ok(UserResponse.FromEntity(user)),
            Option<User>.Some => Result<UserResponse, Error>.Err(Error.New("Account is deactivated", ErrorKind.PermissionDenied)),
            _ => Result<UserResponse, Error>.Err(Error.New("User not found", ErrorKind.NotFound))
        });
    }
}
