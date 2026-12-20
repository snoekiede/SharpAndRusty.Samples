using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Validation;

namespace LibraryReference.Api.Services;

public sealed class ReminderService(
    ILibraryRepository repository,
    ILogger<ReminderService> logger) : IReminderService
{
    public async Task<Result<ReminderResponse, Error>> SendReminderAsync(
        int userId,
        int? bookId,
        int sentByUserId,
        string message,
        CancellationToken ct = default)
    {
        var created = await repository.CreateReminderAsync(userId, bookId, sentByUserId, message, ct);
        return created
            .Inspect(r => logger.LogInformation("Reminder {ReminderId} sent to user {UserId} by librarian {LibrarianId}", r.Id, r.UserId, r.SentByUserId))
            .Map(ReminderResponse.FromRow);
    }

    public async Task<Result<IReadOnlyList<ReminderResponse>, Error>> GetRemindersForUserAsync(int userId, CancellationToken ct = default)
    {
        return await repository.GetRemindersForUserAsync(userId, ct)
            .MapAsync(
                rows => (IReadOnlyList<ReminderResponse>)rows.Select(ReminderResponse.FromRow).ToList(),
                ct);
    }

    public async Task<Result<ReminderResponse, Error>> MarkAsReadAsync(int reminderId, int userId, CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(reminderId, "reminder id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, ReminderResponse>(_ => null!);
        }

        var updated = await repository.MarkReminderReadAsync(reminderId, userId, ct);
        return updated.Bind(option => option switch
        {
            Option<ReminderRow>.Some(var row) => Result<ReminderResponse, Error>.Ok(ReminderResponse.FromRow(row)),
            _ => Result<ReminderResponse, Error>.Err(Error.New("Reminder not found", ErrorKind.NotFound))
        });
    }
}
