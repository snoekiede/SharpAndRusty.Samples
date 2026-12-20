using Esox.SharpAndRusty.AspNetCore;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Controllers;

/// <summary>
/// Reminder messaging endpoints: librarians send reminders for overdue books; readers view and acknowledge them.
/// </summary>
[ApiController]
[Route("reminders")]
[Authorize]
[Produces("application/json")]
public sealed class RemindersController(IReminderService reminderService) : ControllerBase
{
    /// <summary>Send a reminder message to a user (Librarian only).</summary>
    [HttpPost]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(ReminderResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SendReminder([FromBody] SendReminderRequest request, CancellationToken ct)
    {
        var senderIdResult = User.GetCurrentUserId();
        if (senderIdResult.IsFailure)
        {
            return senderIdResult.ToActionResult();
        }

        var senderId = senderIdResult.UnwrapOr(0);
        var validation = RequestValidators.ValidateReminder(request);
        return await validation.Match(
            async data => (await reminderService.SendReminderAsync(data.UserId, request.BookId, senderId, data.Message, ct))
                .ToCreatedResult(r => $"/reminders/{r.Id}"),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Get all reminders for the currently logged-in user.</summary>
    [HttpGet("my")]
    [ProducesResponseType(typeof(IReadOnlyList<ReminderResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyReminders(CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        return await userIdResult.Match(
            async userId => (await reminderService.GetRemindersForUserAsync(userId, ct)).ToActionResult(),
            _ => Task.FromResult(userIdResult.ToActionResult()));
    }

    /// <summary>Mark a reminder as read by the logged-in recipient.</summary>
    [HttpPost("{id:int}/read")]
    [ProducesResponseType(typeof(ReminderResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsRead(int id, CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        return await userIdResult.Match(
            async userId => (await reminderService.MarkAsReadAsync(id, userId, ct)).ToActionResult(),
            _ => Task.FromResult(userIdResult.ToActionResult()));
    }
}
