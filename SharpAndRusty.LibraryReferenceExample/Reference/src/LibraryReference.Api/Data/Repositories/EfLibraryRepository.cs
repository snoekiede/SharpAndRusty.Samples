using Esox.SharpAndRusty.EntityFrameworkCore.Extensions;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// PostgreSQL + EF Core implementation of <see cref="ILibraryRepository"/> using
/// <c>Esox.SharpAndRusty.EntityFrameworkCore</c> safe execution and <see cref="Option{T}"/> helpers.
/// </summary>
public sealed class EfLibraryRepository(LibraryDbContext dbContext, TimeProvider timeProvider) : ILibraryRepository
{
    // Transaction-scoped advisory lock guarding every change to the set of active librarians (setup, deactivate,
    // delete). Row locks cannot protect "at least one librarian remains" because the rule spans several rows.
    //
    // Lock acquisition order used across the repository (always acquire in this order to avoid deadlocks):
    //   1. librarian-set advisory lock   (setup, deactivate, delete user)
    //   2. books row   FOR UPDATE        (borrow, return, delete book)
    //   3. users row   FOR SHARE/UPDATE  (borrow takes SHARE, delete/deactivate user take UPDATE)
    //   4. loan row    FOR UPDATE        (return, after locking its book)
    private const long LibrarianSetLockKey = 0x4C49425F4C4942L;

    private Task<int> LockLibrarianSetAsync(CancellationToken ct) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LibrarianSetLockKey})", ct);
    public async Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync<LibraryDbContext, IReadOnlyList<Book>>(
            async (ctx, token) =>
            {
                IQueryable<Book> query = ctx.Books
                    .AsNoTracking()
                    .Where(b => b.DeletedAt == null);

                if (search is Option<string>.Some(var term) && !string.IsNullOrWhiteSpace(term))
                {
                    var pattern = $"%{term.Trim()}%";
                    query = query.Where(b =>
                        EF.Functions.ILike(b.Title, pattern) ||
                        EF.Functions.ILike(b.Author, pattern) ||
                        (b.Description != null && EF.Functions.ILike(b.Description, pattern)));
                }

                return await query.OrderBy(b => b.Id).ToListAsync(token);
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
            Description = string.IsNullOrWhiteSpace(description) ? null : description,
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
        book.Description = string.IsNullOrWhiteSpace(description) ? null : description;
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
    public async Task<Result<Option<int>, Error>> SoftDeleteBookIfNotBorrowedAsync(int id, CancellationToken ct = default)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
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

    public async Task<Result<bool, Error>> HasAnyLibrarianAsync(CancellationToken ct = default)
    {
        var result = await dbContext.ExecuteSafeAsync(
            (ctx, token) => ctx.Users
                .AsNoTracking()
                .AnyAsync(u => u.DeletedAt == null && u.Role == UserRole.Librarian, token),
            ct);

        return result.MapError(err => DbErrorMapper.ToDomainError(err, "Unable to check library initialization status"));
    }

    public async Task<Result<User, Error>> CreateInitialLibrarianAsync(
        string fullName,
        string email,
        string passwordHash,
        CancellationToken ct = default)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Under Read Committed two concurrent setup requests can both observe an empty system. The advisory
            // lock makes the check-then-insert atomic; the second request waits, then sees the first librarian.
            await LockLibrarianSetAsync(ct);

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
                Email = email.ToLowerInvariant(),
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
    }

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

        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Lock order: librarian set (advisory) -> user row. Taken before reading so that two librarians
            // cannot deactivate each other concurrently, each seeing the other as the remaining active librarian.
            if (!isActive)
            {
                await LockLibrarianSetAsync(ct);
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

        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // Lock order: librarian set (advisory) -> user row. The advisory lock makes the remaining-librarian
            // check atomic with the delete, so two librarians cannot delete each other concurrently.
            await LockLibrarianSetAsync(ct);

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

    public async Task<Result<BorrowedBook, Error>> BorrowBookAsync(
        int bookId,
        int userId,
        int loanDays,
        CancellationToken ct = default)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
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
    }

    // A librarian can return a loan even when its reader is inactive or deleted.
    public async Task<Result<BorrowedBook, Error>> ReturnLoanAsync(
        int loanId,
        int actingUserId,
        bool isLibrarian,
        CancellationToken ct = default)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async () =>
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
    }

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

        var strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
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
                    return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(bookErr, "Unable to verify book"));
                }

                if (!bookResult.TryGetValue(out var foundBook) || foundBook is not Option<Book>.Some)
                {
                    return Result<ReminderRow, Error>.Err(Error.New("Book not found", ErrorKind.NotFound));
                }
            }

            var userExists = await dbContext.ExecuteSafeAsync(
                (ctx, token) => ctx.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.DeletedAt == null, token),
                ct);

            if (userExists.TryGetError(out var userErr))
            {
                return Result<ReminderRow, Error>.Err(DbErrorMapper.ToDomainError(userErr, "Unable to verify recipient user"));
            }

            if (!userExists.TryGetValue(out var exists) || !exists)
            {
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
