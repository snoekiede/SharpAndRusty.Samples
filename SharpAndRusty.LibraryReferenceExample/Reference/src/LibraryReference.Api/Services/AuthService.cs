using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;

namespace LibraryReference.Api.Services;

public sealed class AuthService(
    ILibraryRepository repository,
    IRsaPasswordCipher passwordCipher,
    IJwtTokenService jwtTokenService,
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
        CancellationToken ct = default)
    {
        var encryptedPassword = passwordCipher.Encrypt(password);
        var created = await repository.CreateInitialLibrarianAsync(fullName, email, encryptedPassword, ct);

        return created
            .Inspect(user => logger.LogInformation("Initial librarian created: {UserId} ({Email})", user.Id, user.Email))
            .Map(user => new AuthResponse(jwtTokenService.GenerateToken(user), UserResponse.FromEntity(user)));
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

        var encryptedPassword = passwordCipher.Encrypt(password);
        var created = await repository.CreateUserAsync(fullName, email, encryptedPassword, UserRole.Reader, ct);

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
        return found.Bind(option =>
        {
            if (option is not Option<User>.Some(var user))
            {
                return Result<AuthResponse, Error>.Err(
                    Error.New("Invalid email or password", ErrorKind.PermissionDenied)
                        .WithMetadata("reason", "invalid_credentials"));
            }

            if (!passwordCipher.Verify(password, user.EncryptedPassword))
            {
                return Result<AuthResponse, Error>.Err(
                    Error.New("Invalid email or password", ErrorKind.PermissionDenied)
                        .WithMetadata("reason", "invalid_credentials"));
            }

            if (!user.IsActive)
            {
                return Result<AuthResponse, Error>.Err(Error.New("Your account has been deactivated by a librarian", ErrorKind.PermissionDenied));
            }

            var token = jwtTokenService.GenerateToken(user);
            return Result<AuthResponse, Error>.Ok(new AuthResponse(token, UserResponse.FromEntity(user)));
        });
    }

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
