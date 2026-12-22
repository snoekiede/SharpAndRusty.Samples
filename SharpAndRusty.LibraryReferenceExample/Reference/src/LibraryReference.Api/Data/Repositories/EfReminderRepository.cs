using Esox.SharpAndRusty.EntityFrameworkCore.Extensions;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// PostgreSQL + EF Core implementation of <see cref="IReminderRepository"/>.
/// </summary>
public sealed class EfReminderRepository(LibraryDbContext dbContext, TimeProvider timeProvider) : IReminderRepository
{
    public async Task<Result<ReminderRow, Error>> CreateReminderAsync(
        int userId,
        int? bookId,
        int sentByUserId,
        string message,
        CancellationToken ct = default)
    {
        if (bookId is <= 0)
        {
            return Result<ReminderRow, Error>.Err(Error.New("bookId must be a positive integer", ErrorKind.InvalidInput));
        }

        return await RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            if (bookId is int id)
            {
                var bookResult = await dbContext.ExecuteSafeAsync(
                    (ctx, token) => ctx.Books
                        .FromSqlInterpolated($"SELECT *, xmin FROM books WHERE id = {id} AND deleted_at IS NULL FOR SHARE")
                        .AsNoTracking()
                        .SingleOrNoneAsync(token),
                    ct);

                if (bookResult.TryGetError(out var bookErr))
                {
                    await transaction.RollbackAsync(ct);
                    return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(bookErr, "Unable to verify book"));
                }

                if (!bookResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some)
                {
                    await transaction.RollbackAsync(ct);
                    return Result<ReminderRow, Error>.Err(Error.New("Book not found", ErrorKind.NotFound));
                }
            }

            var userExists = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.DeletedAt == null, token),
                ct);

            if (userExists.TryGetError(out var userErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(userErr, "Unable to verify recipient user"));
            }

            if (!userExists.TryGetValue(out var exists) || !exists)
            {
                await transaction.RollbackAsync(ct);
                return Result<ReminderRow, Error>.Err(Error.New("Recipient user not found", ErrorKind.NotFound));
            }

            var reminder = new Reminder
            {
                UserId = userId,
                BookId = bookId,
                SentByUserId = sentByUserId,
                Message = message,
                CreatedAt = timeProvider.GetUtcNow()
            };

            dbContext.Reminders.Add(reminder);
            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(saveErr, "Unable to send reminder"));
            }

            var loaded = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Reminders
                    .AsNoTracking()
                    .Where(r => r.Id == reminder.Id)
                    .Select(r => new ReminderRow(
                        r.Id,
                        r.UserId,
                        r.BookId,
                        r.Book != null ? r.Book.Title : null,
                        r.SentByUserId,
                        r.SentByUser.FullName,
                        r.Message,
                        r.CreatedAt,
                        r.ReadAt))
                    .SingleAsync(token),
                ct);

            if (loaded.TryGetError(out var loadErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(loadErr, "Unable to load created reminder"));
            }

            await transaction.CommitAsync(ct);
            return loaded.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to load created reminder"));
        });
    }

    public async Task<Result<IReadOnlyList<ReminderRow>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<ReminderRow>>(
            async (ctx, token) => await ctx.Reminders
                .AsNoTracking()
                .Where(r => r.UserId == userId)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new ReminderRow(
                    r.Id,
                    r.UserId,
                    r.BookId,
                    r.Book != null ? r.Book.Title : null,
                    r.SentByUserId,
                    r.SentByUser.FullName,
                    r.Message,
                    r.CreatedAt,
                    r.ReadAt))
                .ToListAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to fetch reminders"));
    }

    public async Task<Result<Option<ReminderRow>, Error>> MarkReminderReadAsync(int reminderId, int userId, CancellationToken ct = default)
    {
        var findResult = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Reminders
                .Where(r => r.Id == reminderId && r.UserId == userId)
                .SingleOrNoneAsync(token),
            ct);

        if (findResult.TryGetError(out var findErr))
        {
            return Result<Option<ReminderRow>, Error>.Err(DbErrorMapper.ToDomainError(findErr, "Unable to find reminder"));
        }

        if (!findResult.TryGetValue(out var foundReminder) || foundReminder is not Option<Reminder>.Some(var reminder))
        {
            return Result<Option<ReminderRow>, Error>.Ok(new Option<ReminderRow>.None());
        }

        reminder.ReadAt ??= timeProvider.GetUtcNow();

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        if (saveResult.TryGetError(out var saveErr))
        {
            return Result<Option<ReminderRow>, Error>.Err(DbErrorMapper.ToDomainError(saveErr, "Unable to update reminder"));
        }

        var loaded = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Reminders
                .AsNoTracking()
                .Where(r => r.Id == reminder.Id)
                .Select(r => new ReminderRow(
                    r.Id,
                    r.UserId,
                    r.BookId,
                    r.Book != null ? r.Book.Title : null,
                    r.SentByUserId,
                    r.SentByUser.FullName,
                    r.Message,
                    r.CreatedAt,
                    r.ReadAt))
                .SingleAsync(token),
            ct);

        return loaded
            .Map(row => (Option<ReminderRow>)new Option<ReminderRow>.Some(row))
            .MapError(err => DbErrorMapper.ToDomainError(err, "Unable to load reminder"));
    }
}
