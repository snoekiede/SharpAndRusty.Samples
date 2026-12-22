using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// Composite PostgreSQL + EF Core implementation of <see cref="ILibraryRepository"/> delegating
/// to domain-scoped repositories (<see cref="EfBookRepository"/>, <see cref="EfUserRepository"/>,
/// <see cref="EfLoanRepository"/>, and <see cref="EfReminderRepository"/>).
/// </summary>
public sealed class EfLibraryRepository(
    IBookRepository books,
    IUserRepository users,
    ILoanRepository loans,
    IReminderRepository reminders) : ILibraryRepository
{
    public EfLibraryRepository(LibraryDbContext dbContext, TimeProvider timeProvider)
        : this(
            new EfBookRepository(dbContext, timeProvider),
            new EfUserRepository(dbContext, timeProvider),
            new EfLoanRepository(dbContext, timeProvider),
            new EfReminderRepository(dbContext, timeProvider))
    {
    }

    // Books
    public Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default) =>
        books.ListBooksAsync(search, ct);

    public Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, int? page, int? pageSize, CancellationToken ct = default) =>
        books.ListBooksAsync(search, page, pageSize, ct);

    public Task<Result<Option<Book>, Error>> FindBookByIdAsync(int id, CancellationToken ct = default) =>
        books.FindBookByIdAsync(id, ct);

    public Task<Result<Book, Error>> CreateBookAsync(string title, string author, string? description, int? yearOfPublication, CancellationToken ct = default) =>
        books.CreateBookAsync(title, author, description, yearOfPublication, ct);

    public Task<Result<Option<Book>, Error>> UpdateBookAsync(int id, string title, string author, string? description, int? yearOfPublication, uint? expectedVersion, CancellationToken ct = default) =>
        books.UpdateBookAsync(id, title, author, description, yearOfPublication, expectedVersion, ct);

    public Task<Result<Option<int>, Error>> SoftDeleteBookIfNotBorrowedAsync(int id, CancellationToken ct = default) =>
        books.SoftDeleteBookIfNotBorrowedAsync(id, ct);

    // Users
    public Task<Result<bool, Error>> HasAnyLibrarianAsync(CancellationToken ct = default) =>
        users.HasAnyLibrarianAsync(ct);

    public Task<Result<User, Error>> CreateInitialLibrarianAsync(string fullName, string email, string passwordHash, CancellationToken ct = default) =>
        users.CreateInitialLibrarianAsync(fullName, email, passwordHash, ct);

    public Task<Result<IReadOnlyList<User>, Error>> ListUsersAsync(CancellationToken ct = default) =>
        users.ListUsersAsync(ct);

    public Task<Result<Option<User>, Error>> FindUserByIdAsync(int id, CancellationToken ct = default) =>
        users.FindUserByIdAsync(id, ct);

    public Task<Result<Option<User>, Error>> FindUserByEmailAsync(string email, CancellationToken ct = default) =>
        users.FindUserByEmailAsync(email, ct);

    public Task<Result<User, Error>> CreateUserAsync(string fullName, string email, string passwordHash, UserRole role, CancellationToken ct = default) =>
        users.CreateUserAsync(fullName, email, passwordHash, role, ct);

    public Task<Result<Option<User>, Error>> UpdateUserAsync(int id, string fullName, string email, CancellationToken ct = default) =>
        users.UpdateUserAsync(id, fullName, email, ct);

    public Task<Result<Option<User>, Error>> UpdateUserPasswordHashAsync(int id, string passwordHash, CancellationToken ct = default) =>
        users.UpdateUserPasswordHashAsync(id, passwordHash, ct);

    public Task<Result<Option<User>, Error>> SetUserActiveStatusAsync(int targetUserId, int actingUserId, bool isActive, CancellationToken ct = default) =>
        users.SetUserActiveStatusAsync(targetUserId, actingUserId, isActive, ct);

    public Task<Result<Option<int>, Error>> SoftDeleteUserAsync(int targetUserId, int actingUserId, CancellationToken ct = default) =>
        users.SoftDeleteUserAsync(targetUserId, actingUserId, ct);

    // Loans
    public Task<Result<BorrowedBook, Error>> BorrowBookAsync(int bookId, int userId, int loanDays, CancellationToken ct = default) =>
        loans.BorrowBookAsync(bookId, userId, loanDays, ct);

    public Task<Result<BorrowedBook, Error>> ReturnLoanAsync(int loanId, int actingUserId, bool isLibrarian, CancellationToken ct = default) =>
        loans.ReturnLoanAsync(loanId, actingUserId, isLibrarian, ct);

    public Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowedBooksAsync(int userId, CancellationToken ct = default) =>
        loans.GetUserBorrowedBooksAsync(userId, ct);

    public Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowHistoryAsync(int userId, CancellationToken ct = default) =>
        loans.GetUserBorrowHistoryAsync(userId, ct);

    public Task<Result<IReadOnlyList<OverdueBookRow>, Error>> GetOverdueBooksAsync(CancellationToken ct = default) =>
        loans.GetOverdueBooksAsync(ct);

    // Reminders
    public Task<Result<ReminderRow, Error>> CreateReminderAsync(int userId, int? bookId, int sentByUserId, string message, CancellationToken ct = default) =>
        reminders.CreateReminderAsync(userId, bookId, sentByUserId, message, ct);

    public Task<Result<IReadOnlyList<ReminderRow>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default) =>
        reminders.GetRemindersForUserAsync(userId, ct);

    public Task<Result<Option<ReminderRow>, Error>> MarkReminderReadAsync(int reminderId, int userId, CancellationToken ct = default) =>
        reminders.MarkReminderReadAsync(reminderId, userId, ct);
}
