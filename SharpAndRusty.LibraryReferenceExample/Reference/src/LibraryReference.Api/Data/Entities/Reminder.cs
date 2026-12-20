namespace LibraryReference.Api.Data.Entities;

/// <summary>
/// Database entity for overdue reminder messages sent by librarians to readers.
/// </summary>
public sealed class Reminder
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int? BookId { get; set; }
    public int SentByUserId { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }

    public User User { get; set; } = null!;
    public Book? Book { get; set; }
    public User SentByUser { get; set; } = null!;
}
