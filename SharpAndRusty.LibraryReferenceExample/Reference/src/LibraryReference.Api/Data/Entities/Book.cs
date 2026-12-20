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

    /// <summary>
    /// Denormalised copy of "no active loan exists for this book" (<c>borrowed_books.returned_at IS NULL</c>).
    /// It is kept deliberately so catalogue listings and the availability filter stay a single-table read instead of
    /// an anti-join. The loan record is the source of truth: every code path that creates or closes a loan changes
    /// this flag in the same transaction while holding the book's row lock, and the partial unique index
    /// <c>idx_one_active_borrow_per_book</c> backs the rule at the database level.
    /// </summary>
    public bool Available { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>PostgreSQL <c>xmin</c> system column, used as an optimistic concurrency token.</summary>
    public uint Version { get; set; }

    public ICollection<BorrowedBook> BorrowRecords { get; set; } = [];
}
