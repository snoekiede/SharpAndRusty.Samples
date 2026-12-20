namespace LibraryReference.Api.Data.Entities;

/// <summary>
/// Database entity for the <c>books</c> table.
/// Kept separate from API request/response contracts.
/// </summary>
public sealed class Book
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int? YearOfPublication { get; set; }
    public bool Available { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public ICollection<BorrowedBook> BorrowRecords { get; set; } = [];
}
