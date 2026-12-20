using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;

namespace LibraryReference.Api.Services;

public interface IReminderService
{
    Task<Result<ReminderResponse, Error>> SendReminderAsync(int userId, int? bookId, int sentByUserId, string message, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ReminderResponse>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default);
    Task<Result<ReminderResponse, Error>> MarkAsReadAsync(int reminderId, int userId, CancellationToken ct = default);
}
