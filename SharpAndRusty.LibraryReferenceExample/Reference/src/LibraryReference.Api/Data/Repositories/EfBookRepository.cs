using Esox.SharpAndRusty.EntityFrameworkCore.Extensions;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// PostgreSQL + EF Core implementation of <see cref="IBookRepository"/>.
/// </summary>
public sealed class EfBookRepository(LibraryDbContext dbContext, TimeProvider timeProvider) : IBookRepository
{
    public Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default) =>
        ListBooksAsync(search, page: null, pageSize: null, ct);

    public async Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(
        Option<string> search,
        int? page,
        int? pageSize,
        CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<Book>>(
            async (ctx, token) =>
            {
                IQueryable<Book> query = ctx.Books
                    .AsNoTracking()
                    .Where(b => b.DeletedAt == null);

                if (search is Option<string>.Some(var term) && !string.IsNullOrWhiteSpace(term))
                {
                    var pattern = RepositoryHelpers.EscapeLikePattern(term);
                    query = query.Where(b =>
                        EF.Functions.ILike(b.Title, pattern, RepositoryHelpers.LikeEscapeChar) ||
                        EF.Functions.ILike(b.Author, pattern, RepositoryHelpers.LikeEscapeChar) ||
                        (b.Description != null && EF.Functions.ILike(b.Description, pattern, RepositoryHelpers.LikeEscapeChar)));
                }

                query = query.OrderBy(b => b.Id);

                if (page is int p && pageSize is int ps)
                {
                    query = query.Skip((p - 1) * ps).Take(ps);
                }

                return await query.ToListAsync(token);
            },
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to list books"));
    }

    public async Task<Result<Option<Book>, Error>> FindBookByIdAsync(int id, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Books
                .AsNoTracking()
                .Where(b => b.Id == id && b.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to fetch book {id}"));
    }

    public async Task<Result<Book, Error>> CreateBookAsync(
        string title,
        string author,
        string? description,
        int? yearOfPublication,
        CancellationToken ct = default)
    {
        var now = timeProvider.GetUtcNow();
        var book = new Book
        {
            Title = title,
            Author = author,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            YearOfPublication = yearOfPublication is > 0 ? yearOfPublication : null,
            Available = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        dbContext.Books.Add(book);

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        return saveResult
            .Map(_ => book)
            .MapError(err => DbErrorMapper.ToDomainError(err, "Unable to create book"));
    }

    public async Task<Result<Option<Book>, Error>> UpdateBookAsync(
        int id,
        string title,
        string author,
        string? description,
        int? yearOfPublication,
        uint? expectedVersion,
        CancellationToken ct = default)
    {
        var findResult = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Books
                .Where(b => b.Id == id && b.DeletedAt == null)
                .SingleOrNoneAsync(token),
            ct);

        if (findResult.TryGetError(out var findErr))
        {
            return Result<Option<Book>, Error>.Err(DbErrorMapper.ToDomainError(findErr, $"Unable to find book {id} for update"));
        }

        if (!findResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some(var book))
        {
            return Result<Option<Book>, Error>.Ok(new Option<Book>.None());
        }

        // Optimistic concurrency: the UPDATE is guarded by the row's xmin. A client-supplied version rejects edits
        // made against a stale copy; without one, the version read above still guards the read-to-save window.
        if (expectedVersion is { } version)
        {
            dbContext.Entry(book).Property(b => b.Version).OriginalValue = version;
        }

        book.Title = title;
        book.Author = author;
        book.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        book.YearOfPublication = yearOfPublication is > 0 ? yearOfPublication : null;
        book.UpdatedAt = timeProvider.GetUtcNow();

        var saveResult = await dbContext.SaveChangesSafeAsync(ct);
        return saveResult
            .Map(_ => (Option<Book>)new Option<Book>.Some(book))
            .MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to update book {id}"));
    }

    /// <summary>
    /// Soft-deletes a book only if it is not currently borrowed, using a row-level lock to prevent races.
    /// </summary>
    public Task<Result<Option<int>, Error>> SoftDeleteBookIfNotBorrowedAsync(int id, CancellationToken ct = default) =>
        RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var bookResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Books
                    .FromSqlInterpolated($"SELECT *, xmin FROM books WHERE id = {id} AND deleted_at IS NULL FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);

            if (bookResult.TryGetError(out var bookErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(DbErrorMapper.ToDomainError(bookErr, $"Unable to lock book {id} for deletion"));
            }

            if (!bookResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some(var book))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Ok(new Option<int>.None());
            }

            var hasActiveLoan = await dbContext.BorrowedBooks
                .AnyAsync(bb => bb.BookId == id && bb.ReturnedAt == null, ct);

            if (!book.Available || hasActiveLoan)
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(
                    Error.New("Cannot delete a book that is currently borrowed", ErrorKind.AlreadyExists));
            }

            book.DeletedAt = timeProvider.GetUtcNow();

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<Option<int>, Error>.Err(DbErrorMapper.ToDomainError(saveErr, $"Unable to delete book {id}"));
            }

            await transaction.CommitAsync(ct);
            return Result<Option<int>, Error>.Ok(new Option<int>.Some(book.Id));
        });
}
