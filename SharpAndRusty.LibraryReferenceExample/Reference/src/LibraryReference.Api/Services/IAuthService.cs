using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;

namespace LibraryReference.Api.Services;

public interface IAuthService
{
    Task<Result<AuthStatusResponse, Error>> GetStatusAsync(CancellationToken ct = default);
    Task<Result<AuthResponse, Error>> SetupInitialLibrarianAsync(string fullName, string email, string password, string? bootstrapSecret, CancellationToken ct = default);
    Task<Result<AuthResponse, Error>> RegisterReaderAsync(string fullName, string email, string password, CancellationToken ct = default);
    Task<Result<AuthResponse, Error>> LoginAsync(string email, string password, CancellationToken ct = default);
    Task<Result<UserResponse, Error>> GetCurrentUserAsync(int userId, CancellationToken ct = default);
}
