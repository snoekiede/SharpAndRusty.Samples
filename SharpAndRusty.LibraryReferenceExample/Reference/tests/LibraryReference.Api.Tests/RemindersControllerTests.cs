using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class RemindersControllerTests
{
    private readonly Mock<ILibraryRepository> _repo = new();
    private readonly RemindersController _controller;

    public RemindersControllerTests()
    {
        var service = new ReminderService(_repo.Object, NullLogger<ReminderService>.Instance);
        _controller = new RemindersController(service);
        SetUser(1, "Librarian");
    }

    private void SetUser(int userId, string role)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Role, role)
        ], "TestAuth");

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
    }

    [Fact]
    public async Task SendReminder_WithValidPayload_Returns201Created()
    {
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.CreateReminderAsync(2, 5, 1, "Please return your book.", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<ReminderRow, Error>.Ok(
                new ReminderRow(10, 2, 5, "Design Patterns", 1, "Ada Lovelace", "Please return your book.", now, null)));

        var result = await _controller.SendReminder(
            new SendReminderRequest(2, "Please return your book.", 5),
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(result);
        var reminder = Assert.IsType<ReminderResponse>(created.Value);
        Assert.Equal("Design Patterns", reminder.BookTitle);
        Assert.Null(reminder.ReadAt);
    }

    [Fact]
    public async Task SendReminder_WithInvalidBookId_RejectsRequestWithoutCreatingReminder()
    {
        var result = await _controller.SendReminder(new SendReminderRequest(2, "message", 0), CancellationToken.None);

        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<BadRequestObjectResult>(result).Value);
        Assert.Contains(problem.Errors.SelectMany(pair => pair.Value), message => message.Contains("bookId must be a positive integer"));
        _repo.Verify(r => r.CreateReminderAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetMyReminders_ReturnsLoggedInReadersReminders()
    {
        SetUser(2, "Reader");
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.GetRemindersForUserAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<ReminderRow>, Error>.Ok(
            [
                new ReminderRow(10, 2, 5, "Design Patterns", 1, "Ada Lovelace", "Overdue!", now, null)
            ]));

        var result = await _controller.GetMyReminders(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var reminders = Assert.IsAssignableFrom<IReadOnlyList<ReminderResponse>>(ok.Value);
        Assert.Single(reminders);
    }

    [Fact]
    public async Task MarkAsRead_WhenOwnedByReader_Returns200WithReadAt()
    {
        SetUser(2, "Reader");
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.MarkReminderReadAsync(10, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<ReminderRow>, Error>.Ok(new Option<ReminderRow>.Some(
                new ReminderRow(10, 2, 5, "Design Patterns", 1, "Ada Lovelace", "Overdue!", now.AddHours(-1), now))));

        var result = await _controller.MarkAsRead(10, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var reminder = Assert.IsType<ReminderResponse>(ok.Value);
        Assert.NotNull(reminder.ReadAt);
    }
}
