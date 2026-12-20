using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
public sealed class ConcurrencyIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.IsAvailable ? postgres.ResetAsync() : Task.CompletedTask;

    public Task DisposeAsync() => Task.CompletedTask;

    private static bool Succeeded<T>(Result<T, Error> result) => result.Match(_ => true, _ => false);

    private static Error? Failure<T>(Result<T, Error> result) => result.Match(_ => (Error?)null, e => e);

    private static void AssertSucceeded<T>(Result<T, Error> result) =>
        Assert.True(Succeeded(result), Failure(result)?.Message);

    /// <summary>Runs every operation on its own context and releases them together.</summary>
    private static async Task<T[]> RunConcurrentlyAsync<T>(params Func<Task<T>>[] operations)
    {
        using var gate = new ManualResetEventSlim(false);
        var tasks = operations
            .Select(op => Task.Run(async () =>
            {
                gate.Wait();
                return await op();
            }))
            .ToArray();
        gate.Set();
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
        if (!postgres.IsAvailable) return;

        var results = await RunConcurrentlyAsync(
            Enumerable.Range(0, 8).Select<int, Func<Task<bool>>>(i => async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    var result = await repository.CreateInitialLibrarianAsync($"Setup {i}", $"setup{i}@example.com", "hash");
                    return Succeeded(result);
                }
            }).ToArray());

        Assert.Equal(1, results.Count(r => r));

        await using var verify = postgres.CreateContext();
        Assert.Equal(1, await verify.Users.CountAsync(u => u.Role == UserRole.Librarian && u.DeletedAt == null));
    }

    [Fact]
    public async Task ConcurrentMutualDeactivation_LeavesAnActiveLibrarian()
    {
        if (!postgres.IsAvailable) return;

        var first = await SeedUserAsync("first@example.com", UserRole.Librarian);
        var second = await SeedUserAsync("second@example.com", UserRole.Librarian);

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repository.SetUserActiveStatusAsync(second.Id, first.Id, false));
                }
            },
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repository.SetUserActiveStatusAsync(first.Id, second.Id, false));
                }
            });

        Assert.Equal(1, results.Count(r => r));

        await using var verify = postgres.CreateContext();
        Assert.Equal(1, await verify.Users.CountAsync(u => u.Role == UserRole.Librarian && u.IsActive && u.DeletedAt == null));
    }

    [Fact]
    public async Task ConcurrentMutualDeletion_LeavesAnActiveLibrarian()
    {
        if (!postgres.IsAvailable) return;

        var first = await SeedUserAsync("first@example.com", UserRole.Librarian);
        var second = await SeedUserAsync("second@example.com", UserRole.Librarian);

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repository.SoftDeleteUserAsync(second.Id, first.Id));
                }
            },
            async () =>
            {
                var repository = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repository.SoftDeleteUserAsync(first.Id, second.Id));
                }
            });

        Assert.Equal(1, results.Count(r => r));

        await using var verify = postgres.CreateContext();
        Assert.Equal(1, await verify.Users.CountAsync(u => u.Role == UserRole.Librarian && u.IsActive && u.DeletedAt == null));
    }

    [Fact]
    public async Task ConcurrentReturns_OfTheSameLoan_OnlyOneSucceeds()
    {
        if (!postgres.IsAvailable) return;

        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var borrowContext);
        await using (borrowContext)
        {
            Assert.True(Succeeded(await repository.BorrowBookAsync(book.Id, reader.Id, DateTimeOffset.UtcNow.AddDays(14))));
        }

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repo.ReturnBookAsync(book.Id, reader.Id));
                }
            },
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repo.ReturnBookOnBehalfAsync(book.Id, reader.Id, librarian.Id));
                }
            });

        Assert.Equal(1, results.Count(r => r));
        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

        await using var verify = postgres.CreateContext();
        Assert.Equal(1, await verify.BorrowedBooks.CountAsync(l => l.BookId == book.Id && l.ReturnedAt != null));
    }

    [Fact]
    public async Task ConcurrentBorrows_OfTheSameBook_OnlyOneSucceeds()
    {
        if (!postgres.IsAvailable) return;

        var readerA = await SeedUserAsync("a@example.com", UserRole.Reader);
        var readerB = await SeedUserAsync("b@example.com", UserRole.Reader);
        var book = await SeedBookAsync();

        var results = await RunConcurrentlyAsync(
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repo.BorrowBookAsync(book.Id, readerA.Id, DateTimeOffset.UtcNow.AddDays(14)));
                }
            },
            async () =>
            {
                var repo = postgres.CreateRepository(out var context);
                await using (context)
                {
                    return Succeeded(await repo.BorrowBookAsync(book.Id, readerB.Id, DateTimeOffset.UtcNow.AddDays(14)));
                }
            });

        Assert.Equal(1, results.Count(r => r));
        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);
    }

    [Fact]
    public async Task ConcurrentBookUpdates_WithTheSameVersion_OnlyOneWins()
    {
        if (!postgres.IsAvailable) return;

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

        Assert.Equal(1, results.Count(Succeeded));

        var loser = results.Select(Failure).Single(e => e is not null)!;
        Assert.Equal(ErrorKind.AlreadyExists, loser.Kind);
    }

    [Fact]
    public async Task UpdateBook_WithStaleVersion_IsRejected_AndKeepsTheNewerChange()
    {
        if (!postgres.IsAvailable) return;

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
            Assert.Equal(ErrorKind.AlreadyExists, Failure(result)!.Kind);
        }

        await using var verify = postgres.CreateContext();
        Assert.Equal("Newer", (await verify.Books.SingleAsync(b => b.Id == book.Id)).Title);
    }

    [Fact]
    public async Task UpdateBook_WithoutVersion_StillWorks()
    {
        if (!postgres.IsAvailable) return;

        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            Assert.True(Succeeded(await repository.UpdateBookAsync(book.Id, "Renamed", "Author", "Description", 2021, null)));
        }
    }

    [Fact]
    public async Task Availability_StaysConsistentWithActiveLoans_ThroughTheWholeLifecycle()
    {
        if (!postgres.IsAvailable) return;

        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();
        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            AssertSucceeded(await repository.BorrowBookAsync(book.Id, reader.Id, DateTimeOffset.UtcNow.AddDays(14)));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);

            AssertSucceeded(await repository.ReturnBookAsync(book.Id, reader.Id));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);

            Assert.True(Succeeded(await repository.BorrowBookAsync(book.Id, reader.Id, DateTimeOffset.UtcNow.AddDays(14))));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);

            Assert.True(Succeeded(await repository.ReturnBookOnBehalfAsync(book.Id, reader.Id, librarian.Id)));
            await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: true);
        }
    }

    [Fact]
    public async Task DeletingAReaderWithAnOutstandingLoan_IsRejected_AndKeepsAvailabilityConsistent()
    {
        if (!postgres.IsAvailable) return;

        var reader = await SeedUserAsync("reader@example.com", UserRole.Reader);
        var librarian = await SeedUserAsync("librarian@example.com", UserRole.Librarian);
        var book = await SeedBookAsync();

        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            Assert.True(Succeeded(await repository.BorrowBookAsync(book.Id, reader.Id, DateTimeOffset.UtcNow.AddDays(14))));

            var deletion = await repository.SoftDeleteUserAsync(reader.Id, librarian.Id);
            Assert.Equal(ErrorKind.AlreadyExists, Failure(deletion)!.Kind);
        }

        await AssertAvailabilityConsistentAsync(book.Id, expectedAvailable: false);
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
