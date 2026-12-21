using System.Data.Common;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class RepositoryResultIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task MissingRecords_ReturnNoneOrTheExpectedDomainError()
    {
        await using var context = postgres.CreateContext();
        var repository = new EfLibraryRepository(context, TimeProvider.System);

        var bookUpdate = await repository.UpdateBookAsync(999, "Title", "Author", null, null, null);
        var bookDelete = await repository.SoftDeleteBookIfNotBorrowedAsync(999);
        var userUpdate = await repository.UpdateUserAsync(999, "Name", "reader@example.com");
        var passwordUpdate = await repository.UpdateUserPasswordHashAsync(999, "hash");
        var active = await repository.SetUserActiveStatusAsync(999, 1, false);
        var userDelete = await repository.SoftDeleteUserAsync(999, 1);
        var reminderRead = await repository.MarkReminderReadAsync(999, 1);
        var borrow = await repository.BorrowBookAsync(999, 1, 14);
        var returned = await repository.ReturnBookAsync(999, 1);
        var reminder = await repository.CreateReminderAsync(999, null, 1, "Message");

        AssertNone(bookUpdate);
        AssertNone(bookDelete);
        AssertNone(userUpdate);
        AssertNone(passwordUpdate);
        AssertNone(active);
        AssertNone(userDelete);
        AssertNone(reminderRead);
        AssertError(borrow, "Book not found");
        AssertError(returned, "No active borrow record found");
        AssertError(reminder, "Recipient user not found");
        Assert.Equal(0, await context.BorrowedBooks.CountAsync());
        Assert.Equal(0, await context.Reminders.CountAsync());
    }

    [Fact]
    public async Task DatabaseQueryFailure_IsNotTreatedAsMissingRecord()
    {
        await using var source = postgres.CreateContext();
        var options = new DbContextOptionsBuilder<LibraryDbContext>()
            .UseNpgsql(source.Database.GetConnectionString())
            .AddInterceptors(new FailingQueryInterceptor())
            .Options;
        await using var context = new LibraryDbContext(options);
        var repository = new EfLibraryRepository(context, TimeProvider.System);

        var book = await repository.UpdateBookAsync(999, "Title", "Author", null, null, null);
        var user = await repository.UpdateUserAsync(999, "Name", "reader@example.com");
        var reminder = await repository.MarkReminderReadAsync(999, 1);

        AssertDatabaseFailure(book, "Unable to find book 999 for update");
        AssertDatabaseFailure(user, "Unable to find user 999 for update");
        AssertDatabaseFailure(reminder, "Unable to find reminder");
    }

    private static void AssertNone<T>(Result<Option<T>, Error> result)
    {
        Assert.True(result.TryGetValue(out var option));
        Assert.IsType<Option<T>.None>(option);
    }

    private static void AssertError<T>(Result<T, Error> result, string message)
    {
        Assert.True(result.TryGetError(out var error));
        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal(message, error.Message);
    }

    private static void AssertDatabaseFailure<T>(Result<Option<T>, Error> result, string context)
    {
        Assert.True(result.TryGetError(out var error));
        Assert.NotEqual(ErrorKind.NotFound, error.Kind);
        Assert.Contains(context, error.GetFullMessage());
    }

    private sealed class FailingQueryInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<InterceptionResult<DbDataReader>>(
                new PostgresException("Injected database failure", "ERROR", "ERROR", "42P01"));
    }
}
