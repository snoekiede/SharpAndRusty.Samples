using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// Read projection for an active or historical borrow record joined with book details.
/// </summary>
public sealed record BorrowedBookRow(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt,
    string Title,
    string Author);

/// <summary>
/// Read projection for an overdue borrow record joined with book and user details.
/// </summary>
public sealed record OverdueBookRow(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt,
    string Title,
    string Author,
    string UserFullName,
    string UserEmail);

/// <summary>
/// Read projection for a reminder message sent to a reader.
/// </summary>
public sealed record ReminderRow(
    int Id,
    int UserId,
    int? BookId,
    string? BookTitle,
    int SentByUserId,
    string SentByName,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

/// <summary>Book catalogue persistence operations.</summary>
public interface IBookRepository
{
    Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default);
    Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, int? page, int? pageSize, CancellationToken ct = default);
    Task<Result<Option<Book>, Error>> FindBookByIdAsync(int id, CancellationToken ct = default);
    Task<Result<Book, Error>> CreateBookAsync(string title, string author, string? description, int? yearOfPublication, CancellationToken ct = default);
    Task<Result<Option<Book>, Error>> UpdateBookAsync(int id, string title, string author, string? description, int? yearOfPublication, uint? expectedVersion, CancellationToken ct = default);
    Task<Result<Option<int>, Error>> SoftDeleteBookIfNotBorrowedAsync(int id, CancellationToken ct = default);
}

/// <summary>User and librarian account persistence operations.</summary>
public interface IUserRepository
{
    Task<Result<bool, Error>> HasAnyLibrarianAsync(CancellationToken ct = default);
    Task<Result<User, Error>> CreateInitialLibrarianAsync(string fullName, string email, string passwordHash, CancellationToken ct = default);
    Task<Result<IReadOnlyList<User>, Error>> ListUsersAsync(CancellationToken ct = default);
    Task<Result<Option<User>, Error>> FindUserByIdAsync(int id, CancellationToken ct = default);
    Task<Result<Option<User>, Error>> FindUserByEmailAsync(string email, CancellationToken ct = default);
    Task<Result<User, Error>> CreateUserAsync(string fullName, string email, string passwordHash, UserRole role, CancellationToken ct = default);
    Task<Result<Option<User>, Error>> UpdateUserAsync(int id, string fullName, string email, CancellationToken ct = default);
    Task<Result<Option<User>, Error>> UpdateUserPasswordHashAsync(int id, string passwordHash, CancellationToken ct = default);
    Task<Result<Option<User>, Error>> SetUserActiveStatusAsync(int targetUserId, int actingUserId, bool isActive, CancellationToken ct = default);
    Task<Result<Option<int>, Error>> SoftDeleteUserAsync(int targetUserId, int actingUserId, CancellationToken ct = default);
}

/// <summary>Transactional borrowing, returning, and loan history persistence operations.</summary>
public interface ILoanRepository
{
    Task<Result<BorrowedBook, Error>> BorrowBookAsync(int bookId, int userId, int loanDays, CancellationToken ct = default);

    /// <summary>Returns the specified loan for its reader or an acting librarian, regardless of the reader's account status.</summary>
    Task<Result<BorrowedBook, Error>> ReturnLoanAsync(int loanId, int actingUserId, bool isLibrarian, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowedBooksAsync(int userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowHistoryAsync(int userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<OverdueBookRow>, Error>> GetOverdueBooksAsync(CancellationToken ct = default);
}

/// <summary>Overdue reminder persistence operations.</summary>
public interface IReminderRepository
{
    Task<Result<ReminderRow, Error>> CreateReminderAsync(int userId, int? bookId, int sentByUserId, string message, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReminderRow>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default);
    Task<Result<Option<ReminderRow>, Error>> MarkReminderReadAsync(int reminderId, int userId, CancellationToken ct = default);
}

/// <summary>
/// Composite database abstraction keeping services and controllers decoupled from EF Core / PostgreSQL.
/// </summary>
public interface ILibraryRepository : IBookRepository, IUserRepository, ILoanRepository, IReminderRepository;
