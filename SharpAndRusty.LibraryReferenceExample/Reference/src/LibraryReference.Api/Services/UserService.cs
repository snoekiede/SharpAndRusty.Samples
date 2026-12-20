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
        var idResult = RequestValidators.ValidatePositiveId(id, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, UserResponse>(_ => null!);
        }

        var found = await repository.FindUserByIdAsync(id, ct);
        return found.Bind(option => option switch
        {
            Option<User>.Some(var user) => Result<UserResponse, Error>.Ok(UserResponse.FromEntity(user)),
            _ => Result<UserResponse, Error>.Err(Error.New("User not found", ErrorKind.NotFound))
        });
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
        var idResult = RequestValidators.ValidatePositiveId(id, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, UserResponse>(_ => null!);
        }

        var updated = await repository.UpdateUserAsync(id, fullName, email, ct);
        return updated.Bind(option => option switch
        {
            Option<User>.Some(var user) => Result<UserResponse, Error>.Ok(UserResponse.FromEntity(user)),
            _ => Result<UserResponse, Error>.Err(Error.New("User not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<UserResponse, Error>> SetActiveStatusAsync(
        int targetUserId,
        int actingUserId,
        bool isActive,
        CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(targetUserId, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, UserResponse>(_ => null!);
        }

        var updated = await repository.SetUserActiveStatusAsync(targetUserId, actingUserId, isActive, ct);
        return updated.Bind(option => option switch
        {
            Option<User>.Some(var user) => Result<UserResponse, Error>.Ok(UserResponse.FromEntity(user)),
            _ => Result<UserResponse, Error>.Err(Error.New("User not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<Unit, Error>> DeleteUserAsync(int targetUserId, int actingUserId, CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(targetUserId, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, Unit>(_ => Unit.Value);
        }

        var deleted = await repository.SoftDeleteUserAsync(targetUserId, actingUserId, ct);
        return deleted.Bind(option => option switch
        {
            Option<int>.Some => Result.Ok(),
            _ => Result<Unit, Error>.Err(Error.New("User not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<IReadOnlyList<HistoryRowResponse>, Error>> GetBorrowHistoryAsync(
        int userId,
        CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(userId, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, IReadOnlyList<HistoryRowResponse>>(_ => []);
        }

        return await repository.GetUserBorrowHistoryAsync(userId, ct)
            .MapAsync(
                rows => (IReadOnlyList<HistoryRowResponse>)rows.Select(HistoryRowResponse.FromRow).ToList(),
                ct);
    }
}
