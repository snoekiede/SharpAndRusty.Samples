using Esox.SharpAndRusty.EntityFrameworkCore.Extensions;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// PostgreSQL + EF Core implementation of <see cref="ILoanRepository"/>.
/// </summary>
public sealed class EfLoanRepository(LibraryDbContext dbContext, TimeProvider timeProvider) : ILoanRepository
{
    public Task<Result<BorrowedBook, Error>> BorrowBookAsync(
        int bookId,
        int userId,
        int loanDays,
        CancellationToken ct = default) =>
        RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var bookResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Books
                    .FromSqlInterpolated($"SELECT *, xmin FROM books WHERE id = {bookId} AND deleted_at IS NULL FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);

            if (bookResult.TryGetError(out var bookErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(bookErr, "Unable to lock book for borrowing"));
            }

            if (!bookResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some(var book))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Book not found", ErrorKind.NotFound));
            }

            if (!book.Available)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Book is not available for borrowing", ErrorKind.AlreadyExists));
            }

            // Lock order is always book, then user. The shared lock lets concurrent borrows by one reader proceed
            // but blocks SoftDeleteUserAsync (exclusive) until this transaction commits; if the delete wins, the
            // deleted_at filter is re-evaluated after it commits and the user is no longer found.
            var userResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Users
                    .FromSqlInterpolated($"SELECT * FROM users WHERE id = {userId} AND deleted_at IS NULL FOR SHARE")
                    .AsNoTracking()
                    .SingleOrNoneAsync(token),
                ct);

            if (userResult.TryGetError(out var userErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(userErr, "Unable to verify user"));
            }

            if (!userResult.TryGetValue(out var foundUser) || foundUser is not Option<User>.Some(var user))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("User not found", ErrorKind.NotFound));
            }

            if (!user.IsActive)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Deactivated users cannot borrow books", ErrorKind.PermissionDenied));
            }

            var now = timeProvider.GetUtcNow();
            var borrowRecord = new BorrowedBook
            {
                BookId = bookId,
                UserId = userId,
                BorrowedAt = now,
                DueDate = now.AddDays(loanDays),
                ReturnedAt = null
            };

            dbContext.BorrowedBooks.Add(borrowRecord);
            book.Available = false;
            book.UpdatedAt = now;

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(saveErr, "Unable to borrow book"));
            }

            await transaction.CommitAsync(ct);
            return Result<BorrowedBook, Error>.Ok(borrowRecord);
        });

    // A librarian can return a loan even when its reader is inactive or deleted.
    public Task<Result<BorrowedBook, Error>> ReturnLoanAsync(
        int loanId,
        int actingUserId,
        bool isLibrarian,
        CancellationToken ct = default) =>
        RepositoryHelpers.ExecuteRetryableAsync(dbContext, async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Discover the book without locking the loan. All writers take the book lock before the loan lock.
            var association = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.BorrowedBooks.AsNoTracking()
                    .Where(loan => loan.Id == loanId)
                    .Select(loan => (int?)loan.BookId)
                    .SingleOrDefaultAsync(token),
                ct);
            if (association.TryGetError(out var associationErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(associationErr, "Unable to retrieve borrow record"));
            }

            if (!association.TryGetValue(out var bookId) || bookId is null)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Loan not found", ErrorKind.NotFound));
            }

            var bookLockResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Books
                    .FromSqlInterpolated($"SELECT *, xmin FROM books WHERE id = {bookId.Value} FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);
            if (bookLockResult.TryGetError(out var bookErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(bookErr, "Unable to lock book for return"));
            }

            var loanResult = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.BorrowedBooks
                    .FromSqlInterpolated($"SELECT * FROM borrowed_books WHERE id = {loanId} FOR UPDATE")
                    .SingleOrNoneAsync(token),
                ct);
            if (loanResult.TryGetError(out var loanErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(loanErr, "Unable to retrieve borrow record"));
            }

            if (!loanResult.TryGetValue(out var foundLoan) || foundLoan is not Option<BorrowedBook>.Some(var loan))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Loan not found", ErrorKind.NotFound));
            }

            // A reused context may already track this loan; refresh it after taking the lock.
            var refreshedLoan = await dbContext.ExecuteSafeAsync(async (ctx, token) =>
            {
                await ctx.Entry(loan).ReloadAsync(token);
                return Unit.Value;
            }, ct);
            if (refreshedLoan.TryGetError(out var refreshErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(refreshErr, "Unable to refresh borrow record"));
            }

            if (!isLibrarian && loan.UserId != actingUserId)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Loan not found", ErrorKind.NotFound));
            }

            if (loan.BookId != bookId.Value)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Loan book association changed", ErrorKind.AlreadyExists));
            }

            if (loan.ReturnedAt is not null)
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Loan has already been returned", ErrorKind.AlreadyExists));
            }

            if (!bookLockResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some(var book))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(Error.New("Unable to find book for return", ErrorKind.Other));
            }

            var refreshedBook = await dbContext.ExecuteSafeAsync(async (ctx, token) =>
            {
                await ctx.Entry(book).ReloadAsync(token);
                return Unit.Value;
            }, ct);
            if (refreshedBook.TryGetError(out var refreshBookErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(refreshBookErr, "Unable to refresh book for return"));
            }

            var now = timeProvider.GetUtcNow();
            loan.ReturnedAt = now;
            loan.ReturnedByUserId = actingUserId;
            book.Available = true;
            book.UpdatedAt = now;

            var saveResult = await dbContext.SaveChangesSafeAsync(ct);
            if (saveResult.TryGetError(out var saveErr))
            {
                await transaction.RollbackAsync(ct);
                return Result<BorrowedBook, Error>.Err(DbErrorMapper.ToDomainError(saveErr, "Unable to return book"));
            }

            await transaction.CommitAsync(ct);
            return Result<BorrowedBook, Error>.Ok(loan);
        });

    public async Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowedBooksAsync(int userId, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<BorrowedBookRow>>(
            async (ctx, token) => await ctx.BorrowedBooks
                .AsNoTracking()
                .Where(bb => bb.UserId == userId && bb.ReturnedAt == null)
                .OrderByDescending(bb => bb.BorrowedAt)
                .Select(bb => new BorrowedBookRow(
                    bb.Id,
                    bb.BookId,
                    bb.UserId,
                    bb.BorrowedAt,
                    bb.DueDate,
                    bb.ReturnedAt,
                    bb.Book.Title,
                    bb.Book.Author))
                .ToListAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to get user borrowed books"));
    }

    public async Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowHistoryAsync(int userId, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<BorrowedBookRow>>(
            async (ctx, token) => await ctx.BorrowedBooks
                .AsNoTracking()
                .Where(bb => bb.UserId == userId)
                .OrderByDescending(bb => bb.BorrowedAt)
                .Select(bb => new BorrowedBookRow(
                    bb.Id,
                    bb.BookId,
                    bb.UserId,
                    bb.BorrowedAt,
                    bb.DueDate,
                    bb.ReturnedAt,
                    bb.Book.Title,
                    bb.Book.Author))
                .ToListAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to fetch borrow history"));
    }

    public async Task<Result<IReadOnlyList<OverdueBookRow>, Error>> GetOverdueBooksAsync(CancellationToken ct = default)
    {
        var now = timeProvider.GetUtcNow();

        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<OverdueBookRow>>(
            async (ctx, token) => await ctx.BorrowedBooks
                .AsNoTracking()
                .Where(bb => bb.ReturnedAt == null && bb.DueDate < now)
                .OrderBy(bb => bb.DueDate)
                .Select(bb => new OverdueBookRow(
                    bb.Id,
                    bb.BookId,
                    bb.UserId,
                    bb.BorrowedAt,
                    bb.DueDate,
                    bb.ReturnedAt,
                    bb.Book.Title,
                    bb.Book.Author,
                    bb.User.FullName,
                    bb.User.Email))
                .ToListAsync(token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to get overdue books"));
    }
}
