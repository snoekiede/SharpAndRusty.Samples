using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;

namespace LibraryReference.Api.Services;

public interface IUserService
{
    Task<Result<IReadOnlyList<UserResponse>, Error>> ListUsersAsync(CancellationToken ct = default);
    Task<Result<UserResponse, Error>> GetUserByIdAsync(int id, CancellationToken ct = default);
    Task<Result<UserResponse, Error>> CreateLibrarianAsync(string fullName, string email, string password, CancellationToken ct = default);
    Task<Result<UserResponse, Error>> UpdateUserAsync(int id, string fullName, string email, CancellationToken ct = default);
    Task<Result<UserResponse, Error>> SetActiveStatusAsync(int targetUserId, int actingUserId, bool isActive, CancellationToken ct = default);
    Task<Result<Unit, Error>> DeleteUserAsync(int targetUserId, int actingUserId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<HistoryRowResponse>, Error>> GetBorrowHistoryAsync(int userId, CancellationToken ct = default);
}
