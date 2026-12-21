using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Identity;

namespace LibraryReference.Api.Services;

/// <summary>
/// Railway-oriented user and librarian management service using <see cref="Result{T, E}"/> and <see cref="Option{T}"/>.
/// </summary>
public sealed class UserService(
    ILibraryRepository repository,
    IPasswordHasher<User> passwordHasher,
    ILogger<UserService> logger) : IUserService
{
    public async Task<Result<IReadOnlyList<UserResponse>, Error>> ListUsersAsync(CancellationToken ct = default)
    {
        return await repository.ListUsersAsync(ct)
            .MapAsync(
                users => (IReadOnlyList<UserResponse>)users.Select(UserResponse.FromEntity).ToList(),
                ct);
    }

    public async Task<Result<UserResponse, Error>> GetUserByIdAsync(int id, CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(id, "user id")
            .BindAsync(validId => repository.FindUserByIdAsync(validId, ct))
            .BindAsync(option => option.ToResult(() => Error.New("User not found", ErrorKind.NotFound)))
            .MapAsync(UserResponse.FromEntity);
    }

    public async Task<Result<UserResponse, Error>> CreateLibrarianAsync(
        string fullName,
        string email,
        string password,
        CancellationToken ct = default)
    {
        var passwordHash = passwordHasher.HashPassword(new User { FullName = fullName, Email = email }, password);
        var result = await repository.CreateUserAsync(fullName, email, passwordHash, UserRole.Librarian, ct);
        return result
            .Inspect(user => logger.LogInformation("Librarian created: {UserId} ({Email})", user.Id, user.Email))
            .InspectErr(err => logger.LogWarning("Unable to create librarian: {Error}", err.GetFullMessage()))
            .Map(UserResponse.FromEntity);
    }

    public async Task<Result<UserResponse, Error>> UpdateUserAsync(
        int id,
        string fullName,
        string email,
        CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(id, "user id")
            .BindAsync(validId => repository.UpdateUserAsync(validId, fullName, email, ct))
            .BindAsync(option => option.ToResult(() => Error.New("User not found", ErrorKind.NotFound)))
            .MapAsync(UserResponse.FromEntity);
    }

    public async Task<Result<UserResponse, Error>> SetActiveStatusAsync(
        int targetUserId,
        int actingUserId,
        bool isActive,
        CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(targetUserId, "user id")
            .BindAsync(validId => repository.SetUserActiveStatusAsync(validId, actingUserId, isActive, ct))
            .BindAsync(option => option.ToResult(() => Error.New("User not found", ErrorKind.NotFound)))
            .MapAsync(UserResponse.FromEntity);
    }

    public async Task<Result<Unit, Error>> DeleteUserAsync(int targetUserId, int actingUserId, CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(targetUserId, "user id")
            .BindAsync(validId => repository.SoftDeleteUserAsync(validId, actingUserId, ct))
            .BindAsync(option => option.ToResult(() => Error.New("User not found", ErrorKind.NotFound)))
            .MapAsync(_ => Unit.Value);
    }

    public async Task<Result<IReadOnlyList<HistoryRowResponse>, Error>> GetBorrowHistoryAsync(
        int userId,
        CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(userId, "user id")
            .BindAsync(validId => repository.GetUserBorrowHistoryAsync(validId, ct)
                .MapAsync(
                    rows => (IReadOnlyList<HistoryRowResponse>)rows.Select(HistoryRowResponse.FromRow).ToList(),
                    ct));
    }
}
