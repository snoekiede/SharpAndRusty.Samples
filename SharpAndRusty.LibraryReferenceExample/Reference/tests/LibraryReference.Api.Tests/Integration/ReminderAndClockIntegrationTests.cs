using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
public sealed class ReminderAndClockIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.IsAvailable ? postgres.ResetAsync() : Task.CompletedTask;
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task CreateReminder_ValidatesReferencedBookAndAllowsNoBook()
    {
        if (!postgres.IsAvailable) return;

        int userId, senderId, bookId, deletedBookId;
        await using (var seed = postgres.CreateContext())
        {
            var user = new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash" };
            var sender = new User { FullName = "Librarian", Email = "librarian@example.com", PasswordHash = "hash", Role = UserRole.Librarian };
            var book = new Book { Title = "Available", Author = "Author" };
            var deletedBook = new Book { Title = "Deleted", Author = "Author", DeletedAt = DateTimeOffset.UtcNow };
            seed.AddRange(user, sender, book, deletedBook);
            await seed.SaveChangesAsync();
            (userId, senderId, bookId, deletedBookId) = (user.Id, sender.Id, book.Id, deletedBook.Id);
        }

        async Task<Result<ReminderRow, Error>> Create(int? id)
        {
            var repo = postgres.CreateRepository(out var context);
            await using (context) return await repo.CreateReminderAsync(userId, id, senderId, "message");
        }

        var missing = await Create(int.MaxValue);
        var deleted = await Create(deletedBookId);
        var invalid = await Create(0);
        var valid = await Create(bookId);
        var withoutBook = await Create(null);

        Assert.True(missing.TryGetError(out var missingError));
        Assert.Equal(ErrorKind.NotFound, missingError.Kind);
        Assert.True(deleted.TryGetError(out var deletedError));
        Assert.Equal(ErrorKind.NotFound, deletedError.Kind);
        Assert.True(invalid.TryGetError(out var invalidError));
        Assert.Equal(ErrorKind.InvalidInput, invalidError.Kind);
        Assert.True(valid.TryGetValue(out var row));
        Assert.Equal(bookId, row.BookId);
        Assert.True(withoutBook.TryGetValue(out var noBookRow));
        Assert.Null(noBookRow.BookId);
        await using var verify = postgres.CreateContext();
        Assert.Equal(2, await verify.Reminders.CountAsync());
    }

    [Fact]
    public async Task GetOverdueBooks_UsesInjectedClockAndStrictBoundary()
    {
        if (!postgres.IsAvailable) return;

        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        await using (var seed = postgres.CreateContext())
        {
            var user = new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash" };
            var overdue = new Book { Title = "Overdue", Author = "Author" };
            var dueNow = new Book { Title = "Due now", Author = "Author" };
            var returned = new Book { Title = "Returned", Author = "Author" };
            seed.AddRange(user, overdue, dueNow, returned);
            seed.BorrowedBooks.AddRange(
                new BorrowedBook { User = user, Book = overdue, BorrowedAt = now.AddDays(-10), DueDate = now.AddSeconds(-1) },
                new BorrowedBook { User = user, Book = dueNow, BorrowedAt = now.AddDays(-10), DueDate = now },
                new BorrowedBook { User = user, Book = returned, BorrowedAt = now.AddDays(-10), DueDate = now.AddDays(-1), ReturnedAt = now });
            await seed.SaveChangesAsync();
        }

        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(now);
        await using var context = postgres.CreateContext();
        var result = await new EfLibraryRepository(context, clock.Object).GetOverdueBooksAsync();

        Assert.True(result.TryGetValue(out var rows));
        Assert.Single(rows);
        Assert.Equal("Overdue", rows[0].Title);
    }
}
