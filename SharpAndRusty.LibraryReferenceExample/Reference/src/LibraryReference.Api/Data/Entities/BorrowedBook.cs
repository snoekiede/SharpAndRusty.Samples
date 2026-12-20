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

    public Book Book { get; set; } = null!;
    public User User { get; set; } = null!;
}
