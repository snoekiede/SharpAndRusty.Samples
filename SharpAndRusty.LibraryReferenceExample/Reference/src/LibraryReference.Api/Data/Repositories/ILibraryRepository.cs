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

/// <summary>
/// Database abstraction keeping services and controllers decoupled from EF Core / PostgreSQL.
/// </summary>
public interface ILibraryRepository
{
    // Books
    Task<Result<IReadOnlyList<Book>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default);
    Task<Result<Option<Book>, Error>> FindBookByIdAsync(int id, CancellationToken ct = default);
    Task<Result<Book, Error>> CreateBookAsync(string title, string author, string? description, int? yearOfPublication, CancellationToken ct = default);
    Task<Result<Option<Book>, Error>> UpdateBookAsync(int id, string title, string author, string? description, int? yearOfPublication, uint? expectedVersion, CancellationToken ct = default);
    Task<Result<Option<int>, Error>> SoftDeleteBookIfNotBorrowedAsync(int id, CancellationToken ct = default);

    // Auth & Users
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

    // Borrowing & Returning (transactional + concurrency-safe)
    Task<Result<BorrowedBook, Error>> BorrowBookAsync(int bookId, int userId, DateTimeOffset dueDate, CancellationToken ct = default);
    Task<Result<BorrowedBook, Error>> ReturnBookAsync(int bookId, int userId, CancellationToken ct = default);

    /// <summary>Records a return of <paramref name="readerUserId"/>'s active loan on behalf of a librarian, even if the reader was deactivated or deleted.</summary>
    Task<Result<BorrowedBook, Error>> ReturnBookOnBehalfAsync(int bookId, int readerUserId, int librarianUserId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowedBooksAsync(int userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BorrowedBookRow>, Error>> GetUserBorrowHistoryAsync(int userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<OverdueBookRow>, Error>> GetOverdueBooksAsync(CancellationToken ct = default);

    // Reminders
    Task<Result<ReminderRow, Error>> CreateReminderAsync(int userId, int? bookId, int sentByUserId, string message, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReminderRow>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default);
    Task<Result<Option<ReminderRow>, Error>> MarkReminderReadAsync(int reminderId, int userId, CancellationToken ct = default);
}
