using Esox.SharpAndRusty.EntityFrameworkCore.Extensions;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// PostgreSQL + EF Core implementation of <see cref="IUserRepository"/>.
/// </summary>
public sealed class EfUserRepository(LibraryDbContext dbContext, TimeProvider timeProvider) : IUserRepository
{
    public async Task<Result<bool, Error>> HasAnyLibrarianAsync(CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .AsNoTracking()
                .AnyAsync(u => u.DeletedAt == null && u.Role == UserRole.Librarian, token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to check library initialization status"));
    }

    public Task<Result<User, Error>> CreateInitialLibrarianAsync(
        string fullName,
        string email,
        string passwordHash,
        CancellationToken ct = default) =>
        RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Under Read Committed two concurrent setup requests can both observe an empty system. The advisory
            // lock makes the check-then-insert atomic; the second request waits, then sees the first librarian.
            await RepositoryHelpers.LockLibrarianSetAsync(dbContext, ct);

            var exists = await dbContext.Users
                .AnyAsync(u => u.DeletedAt == null && u.Role == UserRole.Librarian, ct);

            if (exists)
            {
                await transaction.RollbackAsync(ct);
                return Result<User, Error>.Err(
                    Error.New("Initial librarian has already been created", ErrorKind.AlreadyExists));
            }

            var now = timeProvider.GetUtcNow();
            var librarian = new User
            {
                FullName = fullName,
                Email = email.Trim().ToLowerInvariant(),
                PasswordHash = passwordHash,
                Role = UserRole.Librarian,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };

            dbContext.Users.Add(librarian);

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<User, Error>.Err(DbErrorMapper.ToDomainError(saveErr, "Unable to create initial librarian"));
            }

            await transaction.CommitAsync(ct);
            return Result<User, Error>.Ok(librarian);
        });

    public async Task<Result<IReadOnlyList<User>, Error>> ListUsersAsync(CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<User>>(
            async (ctx, token) => await ctx.Users
                .AsNoTracking()
                .Where(u => u.DeletedAt == null)
                .OrderBy(u => u.Id)
                .ToListAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to list users"));
    }

    public async Task<Result<Option<User>, Error>> FindUserByIdAsync(int id, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .AsNoTracking()
                .Where(u => u.Id == id && u.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to fetch user {id}"));
    }

    public async Task<Result<Option<User>, Error>> FindUserByEmailAsync(string email, CancellationToken ct = default)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var result = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .AsNoTracking()
                .Where(u => u.Email == normalized && u.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to look up user by email"));
    }

    public async Task<Result<User, Error>> CreateUserAsync(
        string fullName,
        string email,
        string passwordHash,
        UserRole role,
        CancellationToken ct = default)
    {
        var now = timeProvider.GetUtcNow();
        var user = new User
        {
            FullName = fullName,
            Email = email.Trim().ToLowerInvariant(),
            PasswordHash = passwordHash,
            Role = role,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.Users.Add(user);

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        return saveResult
            .Map(_ => user)
            .MapError(err => DbErrorMapper.ToDomainError(err, "Unable to create user"));
    }

    public async Task<Result<Option<User>, Error>> UpdateUserAsync(int id, string fullName, string email, CancellationToken ct = default)
    {
        var findResult = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .Where(u => u.Id == id && u.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        if (findResult.TryGetError(out var findErr))
        {
            return Result<Option<User>, Error>.Err(DbErrorMapper.ToDomainError(findErr, $"Unable to find user {id} for update"));
        }

        if (!findResult.TryGetValue(out var foundUser) || foundUser is not Option<User>.Some(var user))
        {
            return Result<Option<User>, Error>.Ok(new Option<User>.None());
        }

        user.FullName = fullName;
        user.Email = email.Trim().ToLowerInvariant();
        user.UpdatedAt = timeProvider.GetUtcNow();

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        return saveResult
            .Map(_ => (Option<User>)new Option<User>.Some(user))
            .MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to update user {id}"));
    }

    public async Task<Result<Option<User>, Error>> UpdateUserPasswordHashAsync(int id, string passwordHash, CancellationToken ct = default)
    {
        var findResult = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .Where(u => u.Id == id && u.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        if (findResult.TryGetError(out var findErr))
        {
            return Result<Option<User>, Error>.Err(DbErrorMapper.ToDomainError(findErr, $"Unable to find user {id} for password update"));
        }

        if (!findResult.TryGetValue(out var foundUser) || foundUser is not Option<User>.Some(var user))
        {
            return Result<Option<User>, Error>.Ok(new Option<User>.None());
        }

        user.PasswordHash = passwordHash;
        user.UpdatedAt = timeProvider.GetUtcNow();

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        return saveResult
            .Map(_ => (Option<User>)new Option<User>.Some(user))
            .MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to update password hash for user {id}"));
    }

    public async Task<Result<Option<User>, Error>> SetUserActiveStatusAsync(
        int targetUserId,
        int actingUserId,
        bool isActive,
        CancellationToken ct = default)
    {
        if (!isActive && targetUserId == actingUserId)
        {
            return Result<Option<User>, Error>.Err(
                Error.New("You cannot deactivate your own account", ErrorKind.InvalidOperation));
        }

        return await RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Lock order: librarian set (advisory) -> user row. Taken before reading so that two librarians
            // cannot deactivate each other concurrently, each seeing the other as the remaining active librarian.
            if (!isActive)
            {
                await RepositoryHelpers.LockLibrarianSetAsync(dbContext, ct);
            }

            var findResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Users
                    .FromSqlInterpolated($"SELECT * FROM users WHERE id = {targetUserId} AND deleted_at IS NULL FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);

            if (findResult.TryGetError(out var findErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<User>, Error>.Err(DbErrorMapper.ToDomainError(findErr, $"Unable to find user {targetUserId}"));
            }

            if (!findResult.TryGetValue(out var foundUser) || foundUser is not Option<User>.Some(var user))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<User>, Error>.Ok(new Option<User>.None());
            }

            if (!isActive && user.Role == UserRole.Librarian && user.IsActive)
            {
                var activeLibrarians = await dbContext.Users
                    .CountAsync(u => u.DeletedAt == null && u.Role == UserRole.Librarian && u.IsActive, ct);

                if (activeLibrarians <= 1)
                {
                    await transaction.RollbackAsync(ct);
                    return Result<Option<User>, Error>.Err(
                        Error.New("At least one active librarian must remain", ErrorKind.AlreadyExists));
                }
            }

            user.IsActive = isActive;
            user.UpdatedAt = timeProvider.GetUtcNow();

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<User>, Error>.Err(DbErrorMapper.ToDomainError(saveErr, $"Unable to update active status for user {targetUserId}"));
            }

            await transaction.CommitAsync(ct);
            return Result<Option<User>, Error>.Ok(new Option<User>.Some(user));
        });
    }

    public async Task<Result<Option<int>, Error>> SoftDeleteUserAsync(
        int targetUserId,
        int actingUserId,
        CancellationToken ct = default)
    {
        if (targetUserId == actingUserId)
        {
            return Result<Option<int>, Error>.Err(
                Error.New("You cannot delete your own account", ErrorKind.InvalidOperation));
        }

        return await RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Lock order: librarian set (advisory) -> user row. The advisory lock makes the remaining-librarian
            // check atomic with the delete, so two librarians cannot delete each other concurrently.
            await RepositoryHelpers.LockLibrarianSetAsync(dbContext, ct);

            // Exclusive row lock on the user. BorrowBookAsync takes a shared lock on the same row, so a loan
            // cannot be created between the outstanding-loan check below and the soft delete.
            var findResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Users
                    .FromSqlInterpolated($"SELECT * FROM users WHERE id = {targetUserId} AND deleted_at IS NULL FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);

            if (findResult.TryGetError(out var findErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(DbErrorMapper.ToDomainError(findErr, $"Unable to find user {targetUserId} for deletion"));
            }

            if (!findResult.TryGetValue(out var foundUser) || foundUser is not Option<User>.Some(var user))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Ok(new Option<int>.None());
            }

            var outstandingLoans = await dbContext.BorrowedBooks
                .CountAsync(bb => bb.UserId == targetUserId && bb.ReturnedAt == null, ct);

            if (outstandingLoans > 0)
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(
                    Error.New(
                        $"Cannot delete a user with {outstandingLoans} outstanding loan(s); record the return of each borrowed book first",
                        ErrorKind.AlreadyExists));
            }

            if (user.Role == UserRole.Librarian && user.IsActive)
            {
                var remainingLibrarians = await dbContext.Users
                    .CountAsync(u => u.DeletedAt == null && u.Role == UserRole.Librarian && u.IsActive && u.Id != targetUserId, ct);

                if (remainingLibrarians < 1)
                {
                    await transaction.RollbackAsync(ct);
                    return Result<Option<int>, Error>.Err(
                        Error.New("At least one active librarian must remain", ErrorKind.AlreadyExists));
                }
            }

            user.DeletedAt = timeProvider.GetUtcNow();
            user.IsActive = false;

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(DbErrorMapper.ToDomainError(saveErr, $"Unable to delete user {targetUserId}"));
            }

            await transaction.CommitAsync(ct);
            return Result<Option<int>, Error>.Ok(new Option<int>.Some(user.Id));
        });
    }
}
