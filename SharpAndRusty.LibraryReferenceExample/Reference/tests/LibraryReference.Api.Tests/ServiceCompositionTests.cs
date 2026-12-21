using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class ServiceCompositionTests
{
    [Theory]
    [InlineData("book-update")]
    [InlineData("book-delete")]
    [InlineData("user-get")]
    [InlineData("user-update")]
    [InlineData("user-active")]
    [InlineData("user-delete")]
    [InlineData("reminder-read")]
    public async Task ValidatedOperations_PreserveResultsAndForwardCancellation(string operation)
    {
        using var source = new CancellationTokenSource();
        var repository = new Mock<ILibraryRepository>(MockBehavior.Strict);
        var failure = Error.New("Repository failure", ErrorKind.Other);
        var book = new Book { Id = 1, Title = "Book", Author = "Author" };
        var user = new User { Id = 1, FullName = "Reader", Email = "reader@example.com" };
        var row = new ReminderRow(1, 2, null, null, 3, "Sender", "Message", DateTimeOffset.UnixEpoch, null);
        var outcome = "success";

        Result<Option<T>, Error> ResultFor<T>(T value) => outcome switch
        {
            "success" => Result<Option<T>, Error>.Ok(new Option<T>.Some(value)),
            "missing" => Result<Option<T>, Error>.Ok(new Option<T>.None()),
            _ => Result<Option<T>, Error>.Err(failure)
        };

        switch (operation)
        {
            case "book-update":
                repository.Setup(r => r.UpdateBookAsync(1, "Book", "Author", null, null, null, source.Token)).ReturnsAsync(() => ResultFor(book));
                break;
            case "book-delete":
                repository.Setup(r => r.SoftDeleteBookIfNotBorrowedAsync(1, source.Token)).ReturnsAsync(() => ResultFor(1));
                break;
            case "user-get":
                repository.Setup(r => r.FindUserByIdAsync(1, source.Token)).ReturnsAsync(() => ResultFor(user));
                break;
            case "user-update":
                repository.Setup(r => r.UpdateUserAsync(1, "Reader", "reader@example.com", source.Token)).ReturnsAsync(() => ResultFor(user));
                break;
            case "user-active":
                repository.Setup(r => r.SetUserActiveStatusAsync(1, 2, true, source.Token)).ReturnsAsync(() => ResultFor(user));
                break;
            case "user-delete":
                repository.Setup(r => r.SoftDeleteUserAsync(1, 2, source.Token)).ReturnsAsync(() => ResultFor(1));
                break;
            case "reminder-read":
                repository.Setup(r => r.MarkReminderReadAsync(1, 2, source.Token)).ReturnsAsync(() => ResultFor(row));
                break;
        }

        var books = new BookService(repository.Object, NullLogger<BookService>.Instance);
        var users = new UserService(repository.Object, Mock.Of<IPasswordHasher<User>>(), NullLogger<UserService>.Instance);
        var reminders = new ReminderService(repository.Object, NullLogger<ReminderService>.Instance);

        async Task<Result<Unit, Error>> Invoke(int id) => operation switch
        {
            "book-update" => (await books.UpdateBookAsync(id, "Book", "Author", null, null, null, source.Token)).Map(_ => Unit.Value),
            "book-delete" => await books.DeleteBookAsync(id, source.Token),
            "user-get" => (await users.GetUserByIdAsync(id, source.Token)).Map(_ => Unit.Value),
            "user-update" => (await users.UpdateUserAsync(id, "Reader", "reader@example.com", source.Token)).Map(_ => Unit.Value),
            "user-active" => (await users.SetActiveStatusAsync(id, 2, true, source.Token)).Map(_ => Unit.Value),
            "user-delete" => await users.DeleteUserAsync(id, 2, source.Token),
            "reminder-read" => (await reminders.MarkAsReadAsync(id, 2, source.Token)).Map(_ => Unit.Value),
            _ => throw new InvalidOperationException(operation)
        };

        var invalid = await Invoke(0);
        Assert.True(invalid.TryGetError(out var invalidError));
        Assert.Equal(ErrorKind.InvalidInput, invalidError.Kind);
        repository.VerifyNoOtherCalls();

        var success = await Invoke(1);
        Assert.True(success.IsSuccess);
        outcome = "missing";
        var missing = await Invoke(1);
        Assert.True(missing.TryGetError(out var missingError));
        Assert.Equal(ErrorKind.NotFound, missingError.Kind);
        Assert.Equal(operation.StartsWith("book") ? "Book not found" : operation == "reminder-read" ? "Reminder not found" : "User not found", missingError.Message);
        outcome = "error";
        var failed = await Invoke(1);
        Assert.True(failed.TryGetError(out var actualError));
        Assert.Same(failure, actualError);
        Assert.Equal(3, repository.Invocations.Count);
    }

    [Fact]
    public async Task ValidOperations_PropagateRepositoryCancellation()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var repository = new Mock<ILibraryRepository>(MockBehavior.Strict);
        repository.Setup(r => r.UpdateBookAsync(1, "Book", "Author", null, null, null, source.Token))
            .Returns(Task.FromCanceled<Result<Option<Book>, Error>>(source.Token));
        repository.Setup(r => r.FindUserByIdAsync(1, source.Token))
            .Returns(Task.FromCanceled<Result<Option<User>, Error>>(source.Token));
        repository.Setup(r => r.MarkReminderReadAsync(1, 2, source.Token))
            .Returns(Task.FromCanceled<Result<Option<ReminderRow>, Error>>(source.Token));
        var books = new BookService(repository.Object, NullLogger<BookService>.Instance);
        var users = new UserService(repository.Object, Mock.Of<IPasswordHasher<User>>(), NullLogger<UserService>.Instance);
        var reminders = new ReminderService(repository.Object, NullLogger<ReminderService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => books.UpdateBookAsync(1, "Book", "Author", null, null, null, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => users.GetUserByIdAsync(1, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reminders.MarkAsReadAsync(1, 2, source.Token));
        Assert.Equal(3, repository.Invocations.Count);
    }

    [Fact]
    public async Task InvalidListIds_TakePrecedenceOverCancellationAndDoNotCallRepository()
    {
        var repository = new Mock<ILibraryRepository>(MockBehavior.Strict);
        var books = new BookService(repository.Object, NullLogger<BookService>.Instance);
        var users = new UserService(repository.Object, Mock.Of<IPasswordHasher<User>>(), NullLogger<UserService>.Instance);
        using var source = new CancellationTokenSource();
        source.Cancel();

        var borrowed = await books.GetUserBorrowedBooksAsync(0, source.Token);
        var history = await users.GetBorrowHistoryAsync(0, source.Token);

        Assert.True(borrowed.TryGetError(out var borrowedError));
        Assert.Equal(ErrorKind.InvalidInput, borrowedError.Kind);
        Assert.True(history.TryGetError(out var historyError));
        Assert.Equal(ErrorKind.InvalidInput, historyError.Kind);
        repository.VerifyNoOtherCalls();
    }
}
