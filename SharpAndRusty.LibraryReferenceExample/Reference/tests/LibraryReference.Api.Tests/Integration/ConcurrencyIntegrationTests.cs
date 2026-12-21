using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ConcurrencyIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static bool Succeeded<T>(Result<T, Error> result) => result.Match(_ => true, _ => false);

    private static Error? Failure<T>(Result<T, Error> result) => result.Match(_ => (Error?)null, e => e);

    private static void AssertSucceeded<T>(Result<T, Error> result) =>
        Assert.True(Succeeded(result), Failure(result)?.Message);

    private static T AssertSome<T>(Result<Option<T>, Error> result)
    {
        Assert.True(result.TryGetValue(out var option), Failure(result)?.Message);
        return Assert.IsType<Option<T>.Some>(option).Value;
    }

    private static void AssertError<T>(Result<T, Error> result, ErrorKind kind, string message)
    {
        Assert.True(result.TryGetError(out var error));
        Assert.Equal(kind, error.Kind);
        Assert.Equal(message, error.Message);
    }

    private static void AssertOneSuccess<T>(Result<T, Error>[] results, ErrorKind kind, string message)
    {
        Assert.Equal(1, results.Count(Succeeded));
        Assert.All(results.Where(r => !Succeeded(r)), result => AssertError(result, kind, message));
    }

    /// <summary>Runs every operation on its own context and releases them together.</summary>
    private static async Task<T[]> RunConcurrentlyAsync<T>(params Func<Task<T>>[] operations)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = operations.Select(async op =>
        {
            await gate.Task;
            return await op();
        }).ToArray();
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    private async Task<User> SeedUserAsync(string email, UserRole role)
    {
        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var result = await repository.CreateUserAsync("Seed " + email, email, "hash", role);
            return result.Match(u => u, e => throw new InvalidOperationException(e.Message));
        }
    }

    private async Task<Book> SeedBookAsync(string title = "Concurrency")
    {
        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var result = await repository.CreateBookAsync(title, "Author", "Description", 2020);
            return result.Match(b => b, e => throw new InvalidOperationException(e.Message));
        }
    }

    [Fact]
    public async Task ConcurrentInitialSetup_CreatesExactlyOneLibrarian()
    {
        var results = await RunConcurrentlyAsync(
            Enumerable.Range(0, 8).Select<int, Func<Task<Result<User, Error>>>>(i => async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repository.CreateInitialLibrarianAsync($"Setup {i}", $"setup{i}@example.com", "hash");
                }
            }).ToArray());

        AssertOneSuccess(results, ErrorKind.AlreadyExists, "Initial librarian has already been created");
        var winner = results.Single(Succeeded);
        Assert.True(winner.TryGetValue(out var librarian));
        await using var verify = postgres.CreateContext();
        var persisted = Assert.Single(await verify.Users.ToListAsync());
        Assert.Equal(librarian.Id, persisted.Id);
        Assert.Equal(UserRole.Librarian, persisted.Role);
        Assert.True(persisted.IsActive);
        Assert.Null(persisted.DeletedAt);
    }

    [Fact]
    public async Task ConcurrentMutualDeactivation_LeavesAnActiveLibrarian()
    {
        var first = await SeedUserAsync("first@example.com", UserRole.Librarian);
        var second = await SeedUserAsync("second@example.com", UserRole.Librarian);

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repository.SetUserActiveStatusAsync(second.Id, first.Id, false);
                }
            },
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repository.SetUserActiveStatusAsync(first.Id, second.Id, false);
                }
            });

        AssertOneSuccess(results, ErrorKind.AlreadyExists, "At least one active librarian must remain");
        var deactivated = AssertSome(results.Single(Succeeded));
        await using var verify = postgres.CreateContext();
        var users = await verify.Users.AsNoTracking().ToListAsync();
        Assert.Equal(2, users.Count);
        Assert.Single(users, u => u.IsActive && u.DeletedAt == null);
        var persisted = Assert.Single(users, u => !u.IsActive);
        Assert.Equal(deactivated.Id, persisted.Id);
        Assert.Null(persisted.DeletedAt);
    }

    [Fact]
    public async Task ConcurrentMutualDeletion_LeavesAnActiveLibrarian()
    {
        var first = await SeedUserAsync("first@example.com", UserRole.Librarian);
        var second = await SeedUserAsync("second@example.com", UserRole.Librarian);

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repository.SoftDeleteUserAsync(second.Id, first.Id);
                }
            },
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repository.SoftDeleteUserAsync(first.Id, second.Id);
                }
            });

        AssertOneSuccess(results, ErrorKind.AlreadyExists, "At least one active librarian must remain");
        var deletedId = AssertSome(results.Single(Succeeded));
        await using var verify = postgres.CreateContext();
        var users = await verify.Users.AsNoTracking().ToListAsync();
        Assert.Equal(2, users.Count);
        Assert.Single(users, u => u.IsActive && u.DeletedAt == null);
        var deleted = Assert.Single(users, u => u.DeletedAt != null);
        Assert.Equal(deletedId, deleted.Id);
        Assert.False(deleted.IsActive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentReturns_OfTheSameLoan_OnlyOneSucceeds(bool secondIsLibrarian)
    {
        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var secondActor = secondIsLibrarian ? librarian.Id : reader.Id;
        var book = await SeedBookAsync();

        int loanId;
        var repository = postgres.CreateRepository(out var borrowContext);
        await using (borrowContext)
        {
            var borrowed = await repository.BorrowBookAsync(book.Id, reader.Id, 14);
            Assert.True(borrowed.TryGetValue(out var borrowedLoan));
            loanId = borrowedLoan.Id;
        }

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.ReturnLoanAsync(loanId, reader.Id, false);
                }
            },
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.ReturnLoanAsync(loanId, secondActor, secondIsLibrarian);
                }
            });

        AssertOneSuccess(results, ErrorKind.AlreadyExists, "Loan has already been returned");
        Assert.True(results.Single(Succeeded).TryGetValue(out var returned));
        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

        await using var verify = postgres.CreateContext();
        var loan = Assert.Single(await verify.BorrowedBooks.Where(l => l.BookId == book.Id).ToListAsync());
        Assert.Equal(loanId, loan.Id);
        Assert.Equal(returned.Id, loan.Id);
        Assert.Equal(reader.Id, loan.UserId);
        var persistedReturnTime = Assert.IsType<DateTimeOffset>(loan.ReturnedAt);
        var resultReturnTime = Assert.IsType<DateTimeOffset>(returned.ReturnedAt);
        Assert.InRange(resultReturnTime - persistedReturnTime, TimeSpan.Zero, TimeSpan.FromMicroseconds(1));
        Assert.Equal(returned.ReturnedByUserId, loan.ReturnedByUserId);
        Assert.Equal(Succeeded(results[0]) ? reader.Id : secondActor, loan.ReturnedByUserId);
    }

    [Fact]
    public async Task ConcurrentBorrows_OfTheSameBook_OnlyOneSucceeds()
    {
        var readerA = await SeedUserAsync("a@example.com", UserRole.Reader);
        var readerB = await SeedUserAsync("b@example.com", UserRole.Reader);
        var book = await SeedBookAsync();

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.BorrowBookAsync(book.Id, readerA.Id, 14);
                }
            },
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.BorrowBookAsync(book.Id, readerB.Id, 14);
                }
            });

        await AssertBorrowRaceAsync(book.Id, results);
    }

    [Fact]
    public async Task TwentyReadersBorrowingTheSameBook_OnlyOneSucceeds()
    {
        var readers = new List<User>();
        for (var i = 0; i < 20; i++)
        {
            readers.Add(await SeedUserAsync($"reader{i}@example.com", UserRole.Reader));
        }
        var book = await SeedBookAsync();

        var results = await RunConcurrentlyAsync(readers.Select<User, Func<Task<Result<BorrowedBook, Error>>>>(reader => async () =>
        {
            var repository = postgres.CreateRepository(out var context);
            await using (context)
            {
                return await repository.BorrowBookAsync(book.Id, reader.Id, 14);
            }
        }).ToArray());

        Assert.Equal(20, results.Length);
        await AssertBorrowRaceAsync(book.Id, results);
    }

    [Fact]
    public async Task ConcurrentBorrowAndReaderDeletion_PreserveLoanAndReaderConsistency()
    {
        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<Result<BorrowedBook, Error>> BorrowAsync()
        {
            await gate.Task;
            var repository = postgres.CreateRepository(out var context);
            await using (context)
                return await repository.BorrowBookAsync(book.Id, reader.Id, 14);
        }

        async Task<Result<Option<int>, Error>> DeleteAsync()
        {
            await gate.Task;
            var repository = postgres.CreateRepository(out var context);
            await using (context)
                return await repository.SoftDeleteUserAsync(reader.Id, librarian.Id);
        }

        var borrowTask = BorrowAsync();
        var deleteTask = DeleteAsync();
        gate.SetResult();
        await Task.WhenAll(borrowTask, deleteTask);
        var borrow = await borrowTask;
        var deletion = await deleteTask;

        await using var verify = postgres.CreateContext();
        var persistedReader = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == reader.Id);
        var persistedBook = await verify.Books.AsNoTracking().SingleAsync(b => b.Id == book.Id);
        var loans = await verify.BorrowedBooks.AsNoTracking().Where(l => l.BookId == book.Id).ToListAsync();
        if (borrow.TryGetValue(out var borrowed))
        {
            AssertError(deletion, ErrorKind.AlreadyExists, "Cannot delete a user with 1 outstanding loan(s); record the return of each borrowed book first");
            Assert.Null(persistedReader.DeletedAt);
            Assert.True(persistedReader.IsActive);
            Assert.False(persistedBook.Available);
            var loan = Assert.Single(loans);
            Assert.Equal(borrowed.Id, loan.Id);
            Assert.Equal(reader.Id, loan.UserId);
            Assert.Null(loan.ReturnedAt);
        }
        else
        {
            AssertError(borrow, ErrorKind.NotFound, "User not found");
            Assert.Equal(reader.Id, AssertSome(deletion));
            Assert.NotNull(persistedReader.DeletedAt);
            Assert.False(persistedReader.IsActive);
            Assert.True(persistedBook.Available);
            Assert.Empty(loans);
        }
    }

    [Fact]
    public async Task ConcurrentBookUpdates_WithTheSameVersion_OnlyOneWins()
    {
        var book = await SeedBookAsync();

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.UpdateBookAsync(book.Id, "Title A", "Author", "Description", 2021, book.Version);
                }
            },
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return await repo.UpdateBookAsync(book.Id, "Title B", "Author", "Description", 2022, book.Version);
                }
            });

        AssertOneSuccess(results, ErrorKind.AlreadyExists, "The record was modified by someone else. Reload it and try again.");
        var winner = AssertSome(results.Single(Succeeded));
        Assert.Contains(winner.Title, new[] { "Title A", "Title B" });
        await using var verify = postgres.CreateContext();
        var persisted = await verify.Books.AsNoTracking().SingleAsync(b => b.Id == book.Id);
        Assert.Equal(winner.Title, persisted.Title);
        Assert.Equal(winner.YearOfPublication, persisted.YearOfPublication);
        Assert.True(persisted.Available);
        Assert.Equal(0, await verify.BorrowedBooks.CountAsync());
    }

    [Fact]
    public async Task UpdateBook_WithStaleVersion_IsRejected_AndKeepsTheNewerChange()
    {
        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var firstContext);
        await using (firstContext)
        {
            Assert.True(Succeeded(await repository.UpdateBookAsync(book.Id, "Newer", "Author", "Description", 2021, book.Version)));
        }

        var stale = postgres.CreateRepository(out var staleContext);
        await using (staleContext)
        {
            var result = await stale.UpdateBookAsync(book.Id, "Stale", "Author", "Description", 2022, book.Version);
            AssertError(result, ErrorKind.AlreadyExists, "The record was modified by someone else. Reload it and try again.");
        }

        await using var verify = postgres.CreateContext();
        Assert.Equal("Newer", (await verify.Books.SingleAsync(b => b.Id == book.Id)).Title);
    }

    [Fact]
    public async Task UpdateBook_WithoutVersion_StillWorks()
    {
        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var updated = AssertSome(await repository.UpdateBookAsync(book.Id, "Renamed", "Author", "Description", 2021, null));
            Assert.Equal(book.Id, updated.Id);
        }
        await using var verify = postgres.CreateContext();
        Assert.Equal("Renamed", (await verify.Books.AsNoTracking().SingleAsync(b => b.Id == book.Id)).Title);
    }

    [Fact]
    public async Task Availability_StaysConsistentWithActiveLoans_ThroughTheWholeLifecycle()
    {
        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();
        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var first = await repository.BorrowBookAsync(book.Id, reader.Id, 14);
            Assert.True(first.TryGetValue(out var firstLoan));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);

            AssertSucceeded(await repository.ReturnLoanAsync(firstLoan.Id, reader.Id, false));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

            var second = await repository.BorrowBookAsync(book.Id, reader.Id, 14);
            Assert.True(second.TryGetValue(out var secondLoan));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);

            AssertSucceeded(await repository.ReturnLoanAsync(secondLoan.Id, librarian.Id, true));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);
        }
    }

    [Fact]
    public async Task DeletingAReaderWithAnOutstandingLoan_IsRejected_AndKeepsAvailabilityConsistent()
    {
        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            Assert.True(Succeeded(await repository.BorrowBookAsync(book.Id, reader.Id, 14)));

            var deletion = await repository.SoftDeleteUserAsync(reader.Id, librarian.Id);
            AssertError(deletion, ErrorKind.AlreadyExists, "Cannot delete a user with 1 outstanding loan(s); record the return of each borrowed book first");
        }

        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);
        await using var verify = postgres.CreateContext();
        var persistedReader = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == reader.Id);
        Assert.Null(persistedReader.DeletedAt);
        Assert.True(persistedReader.IsActive);
        Assert.Single(await verify.BorrowedBooks.Where(l => l.UserId == reader.Id && l.ReturnedAt == null).ToListAsync());
    }

    private async Task AssertBorrowRaceAsync(int bookId, Result<BorrowedBook, Error>[] results)
    {
        AssertOneSuccess(results, ErrorKind.AlreadyExists, "Book is not available for borrowing");
        Assert.True(results.Single(Succeeded).TryGetValue(out var winner));
        await using var verify = postgres.CreateContext();
        var book = await verify.Books.AsNoTracking().SingleAsync(b => b.Id == bookId);
        Assert.False(book.Available);
        var loan = Assert.Single(await verify.BorrowedBooks.AsNoTracking().Where(l => l.BookId == bookId).ToListAsync());
        Assert.Equal(winner.Id, loan.Id);
        Assert.Equal(winner.UserId, loan.UserId);
        Assert.Null(loan.ReturnedAt);
    }

    private async Task AssertAvailabilityConsistentAsync(int bookId, bool expectedAvailable)
    {
        await using var verify = postgres.CreateContext();
        var book = await verify.Books.AsNoTracking().SingleAsync(b => b.Id == bookId);
        var hasActiveLoan = await verify.BorrowedBooks.AnyAsync(l => l.BookId == bookId && l.ReturnedAt == null);

        Assert.Equal(!hasActiveLoan, book.Available);
        Assert.Equal(expectedAvailable, book.Available);
    }
}
