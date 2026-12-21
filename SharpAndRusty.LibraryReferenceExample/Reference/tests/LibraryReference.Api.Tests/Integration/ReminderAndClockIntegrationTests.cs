using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ReminderAndClockIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task CreateReminder_ValidatesReferencedBookAndAllowsNoBook()
    {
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

    [Fact]
    public async Task BookMutations_UseInjectedClock()
    {
        var now = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(() => now);
        await using var context = postgres.CreateContext();
        var repository = new EfLibraryRepository(context, clock.Object);

        var created = await repository.CreateBookAsync("Book", "Author", null, null);
        Assert.True(created.TryGetValue(out var book));
        Assert.Equal(now, book.CreatedAt);
        Assert.Equal(now, book.UpdatedAt);

        now = now.AddDays(1);
        var updated = await repository.UpdateBookAsync(book.Id, "Updated", "Author", null, null, null);
        Assert.True(updated.TryGetValue(out var updatedBook));
        Assert.IsType<Option<Book>.Some>(updatedBook);
        Assert.Equal(now, (await context.Books.AsNoTracking().SingleAsync(b => b.Id == book.Id)).UpdatedAt);

        now = now.AddDays(1);
        var deleted = await repository.SoftDeleteBookIfNotBorrowedAsync(book.Id);
        Assert.True(deleted.TryGetValue(out var deletedBook));
        Assert.IsType<Option<int>.Some>(deletedBook);
        Assert.Equal(now, (await context.Books.AsNoTracking().SingleAsync(b => b.Id == book.Id)).DeletedAt);
        clock.Verify(c => c.GetUtcNow(), Times.Exactly(3));
    }

    [Fact]
    public async Task UserMutations_UseInjectedClock()
    {
        var now = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(() => now);
        await using var context = postgres.CreateContext();
        var repository = new EfLibraryRepository(context, clock.Object);

        var initial = await repository.CreateInitialLibrarianAsync("Librarian", "librarian@example.com", "hash");
        Assert.True(initial.TryGetValue(out var librarian));
        Assert.Equal(now, librarian.CreatedAt);
        Assert.Equal(now, librarian.UpdatedAt);

        now = now.AddDays(1);
        var created = await repository.CreateUserAsync("Reader", "reader@example.com", "hash", UserRole.Reader);
        Assert.True(created.TryGetValue(out var user));
        Assert.Equal(now, user.CreatedAt);
        Assert.Equal(now, user.UpdatedAt);

        now = now.AddDays(1);
        var updated = await repository.UpdateUserAsync(user.Id, "Updated", "reader@example.com");
        Assert.True(updated.TryGetValue(out var updatedUser));
        Assert.IsType<Option<User>.Some>(updatedUser);
        Assert.Equal(now, (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).UpdatedAt);

        now = now.AddDays(1);
        var password = await repository.UpdateUserPasswordHashAsync(user.Id, "new hash");
        Assert.True(password.TryGetValue(out var passwordUser));
        Assert.IsType<Option<User>.Some>(passwordUser);
        Assert.Equal(now, (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).UpdatedAt);

        now = now.AddDays(1);
        var active = await repository.SetUserActiveStatusAsync(user.Id, librarian.Id, false);
        Assert.True(active.TryGetValue(out var activeUser));
        Assert.IsType<Option<User>.Some>(activeUser);
        Assert.Equal(now, (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).UpdatedAt);

        now = now.AddDays(1);
        var deleted = await repository.SoftDeleteUserAsync(user.Id, librarian.Id);
        Assert.True(deleted.TryGetValue(out var deletedUser));
        Assert.IsType<Option<int>.Some>(deletedUser);
        Assert.Equal(now, (await context.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).DeletedAt);
        clock.Verify(c => c.GetUtcNow(), Times.Exactly(6));
    }

    [Fact]
    public async Task BorrowAndReturn_UseOneTimestampPerOperation()
    {
        var start = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var clock = new Mock<TimeProvider>();
        clock.SetupSequence(c => c.GetUtcNow())
            .Returns(start).Returns(start.AddDays(1)).Returns(start.AddDays(2)).Returns(start.AddDays(3));
        int userId, librarianId, bookId;
        await using (var seed = postgres.CreateContext())
        {
            var reader = new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash" };
            var librarian = new User { FullName = "Librarian", Email = "librarian@example.com", PasswordHash = "hash", Role = UserRole.Librarian };
            var book = new Book { Title = "Book", Author = "Author" };
            seed.AddRange(reader, librarian, book);
            await seed.SaveChangesAsync();
            (userId, librarianId, bookId) = (reader.Id, librarian.Id, book.Id);
        }

        await using var context = postgres.CreateContext();
        var repository = new EfLibraryRepository(context, clock.Object);
        var borrowed = await repository.BorrowBookAsync(bookId, userId, 14);
        Assert.True(borrowed.TryGetValue(out var firstLoan));
        Assert.Equal(start, firstLoan.BorrowedAt);
        Assert.Equal(start.AddDays(14), firstLoan.DueDate);
        Assert.Equal(start, (await context.Books.AsNoTracking().SingleAsync(b => b.Id == bookId)).UpdatedAt);

        var returned = await repository.ReturnLoanAsync(firstLoan.Id, userId, false);
        Assert.True(returned.TryGetValue(out var firstReturn));
        Assert.Equal(start.AddDays(1), firstReturn.ReturnedAt);
        Assert.Equal(userId, firstReturn.ReturnedByUserId);
        Assert.Equal(start.AddDays(1), (await context.Books.AsNoTracking().SingleAsync(b => b.Id == bookId)).UpdatedAt);

        var secondBorrow = await repository.BorrowBookAsync(bookId, userId, 14);
        Assert.True(secondBorrow.TryGetValue(out var secondLoan));
        Assert.Equal(start.AddDays(2), secondLoan.BorrowedAt);
        Assert.Equal(start.AddDays(16), secondLoan.DueDate);
        Assert.Equal(start.AddDays(2), (await context.Books.AsNoTracking().SingleAsync(b => b.Id == bookId)).UpdatedAt);

        var onBehalf = await repository.ReturnLoanAsync(secondLoan.Id, librarianId, true);
        Assert.True(onBehalf.TryGetValue(out var secondReturn));
        Assert.Equal(start.AddDays(3), secondReturn.ReturnedAt);
        Assert.Equal(librarianId, secondReturn.ReturnedByUserId);
        Assert.Equal(start.AddDays(3), (await context.Books.AsNoTracking().SingleAsync(b => b.Id == bookId)).UpdatedAt);
        clock.Verify(c => c.GetUtcNow(), Times.Exactly(4));
    }

    [Fact]
    public async Task MarkReminderRead_UsesInjectedClockOnlyForFirstRead()
    {
        var now = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(() => now);
        await using var context = postgres.CreateContext();
        var repository = new EfLibraryRepository(context, clock.Object);
        var createdUser = await repository.CreateUserAsync("Reader", "reader@example.com", "hash", UserRole.Reader);
        Assert.True(createdUser.TryGetValue(out var user));
        var created = await repository.CreateReminderAsync(user.Id, null, user.Id, "message");
        Assert.True(created.TryGetValue(out var reminder));
        Assert.Equal(now, reminder.CreatedAt);
        Assert.Null(reminder.ReadAt);

        now = now.AddDays(1);
        var firstReadAt = now;
        var first = await repository.MarkReminderReadAsync(reminder.Id, user.Id);
        Assert.True(first.TryGetValue(out var firstOption));
        var firstRow = Assert.IsType<Option<ReminderRow>.Some>(firstOption);
        Assert.Equal(firstReadAt, firstRow.Value.ReadAt);

        now = now.AddDays(1);
        var second = await repository.MarkReminderReadAsync(reminder.Id, user.Id);
        Assert.True(second.TryGetValue(out var secondOption));
        var secondRow = Assert.IsType<Option<ReminderRow>.Some>(secondOption);
        Assert.Equal(firstReadAt, secondRow.Value.ReadAt);
        Assert.Equal(firstReadAt, (await context.Reminders.AsNoTracking().SingleAsync(r => r.Id == reminder.Id)).ReadAt);
        clock.Verify(c => c.GetUtcNow(), Times.Exactly(3));
    }
}
