namespace LibraryReference.Api.Data.Entities;

/// <summary>
/// Database entity for the <c>users</c> table.
/// </summary>
public sealed class User
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string EncryptedPassword { get; set; } = string.Empty;
    public UserRole Role { get; set; } = UserRole.Reader;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    public ICollection<BorrowedBook> BorrowRecords { get; set; } = [];
    public ICollection<Reminder> ReceivedReminders { get; set; } = [];
}
