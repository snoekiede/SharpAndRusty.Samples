using LibraryReference.Api.Data.Repositories;

namespace LibraryReference.Api.Contracts;

public sealed record SendReminderRequest(
    int UserId,
    string Message,
    int? BookId = null);

public sealed record ReminderResponse(
    int Id,
    int UserId,
    int? BookId,
    string? BookTitle,
    int SentByUserId,
    string SentByName,
    string Message,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt)
{
    public static ReminderResponse FromRow(ReminderRow row) => new(
        row.Id,
        row.UserId,
        row.BookId,
        row.BookTitle,
        row.SentByUserId,
        row.SentByName,
        row.Message,
        row.CreatedAt,
        row.ReadAt);
}
