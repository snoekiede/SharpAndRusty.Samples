namespace LibraryReference.Api.Data.Entities;

/// <summary>
/// Database entity for the <c>borrowed_books</c> table.
/// </summary>
public sealed class BorrowedBook
{
    public int Id { get; set; }
    public int BookId { get; set; }
    public int UserId { get; set; }
    public DateTimeOffset BorrowedAt { get; set; }
    public DateTimeOffset DueDate { get; set; }
    public DateTimeOffset? ReturnedAt { get; set; }

    /// <summary>The user who recorded the return: the reader themselves, or a librarian acting on their behalf.</summary>
    public int? ReturnedByUserId { get; set; }

    public Book Book { get; set; } = null!;
    public User User { get; set; } = null!;
}
