using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class LoanReturnIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    public Task InitializeAsync() => postgres.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(int Reader, int OtherReader, int Librarian, int Book)> SeedAsync()
    {
        await using var context = postgres.CreateContext();
        var reader = new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash", Role = UserRole.Reader };
        var other = new User { FullName = "Other", Email = "other@example.com", PasswordHash = "hash", Role = UserRole.Reader };
        var librarian = new User { FullName = "Librarian", Email = "librarian@example.com", PasswordHash = "hash", Role = UserRole.Librarian };
        var book = new Book { Title = "Book", Author = "Author", Available = true };
        context.AddRange(reader, other, librarian, book);
        await context.SaveChangesAsync();
        return (reader.Id, other.Id, librarian.Id, book.Id);
    }

    private async Task<BorrowedBook> BorrowAsync(int bookId, int readerId)
    {
        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var result = await repository.BorrowBookAsync(bookId, readerId, 14);
            Assert.True(result.TryGetValue(out var loan));
            return loan;
        }
    }

    private async Task<Result<BorrowedBook, Error>> ReturnAsync(int loanId, int userId, bool isLibrarian)
    {
        var repository = postgres.CreateRepository(out var context);
        await using (context)
            return await repository.ReturnLoanAsync(loanId, userId, isLibrarian);
    }

    private static void AssertError(Result<BorrowedBook, Error> result, ErrorKind kind, string message)
    {
        Assert.True(result.TryGetError(out var error));
        Assert.Equal(kind, error.Kind);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public async Task MissingAndOtherReadersLoan_AreNotFoundAndDoNotChangeState()
    {
        var (reader, other, librarian, book) = await SeedAsync();
        var loan = await BorrowAsync(book, reader);

        AssertError(await ReturnAsync(int.MaxValue, reader, false), ErrorKind.NotFound, "Loan not found");
        AssertError(await ReturnAsync(loan.Id, other, false), ErrorKind.NotFound, "Loan not found");
        await using (var verify = postgres.CreateContext())
        {
            var persisted = await verify.BorrowedBooks.AsNoTracking().SingleAsync();
            Assert.Equal(loan.Id, persisted.Id);
            Assert.Equal(reader, persisted.UserId);
            Assert.Null(persisted.ReturnedAt);
            Assert.Null(persisted.ReturnedByUserId);
            Assert.False((await verify.Books.AsNoTracking().SingleAsync()).Available);
        }

        var returned = await ReturnAsync(loan.Id, librarian, true);
        Assert.True(returned.TryGetValue(out var returnedLoan));
        Assert.Equal(librarian, returnedLoan.ReturnedByUserId);
        AssertError(await ReturnAsync(loan.Id, other, false), ErrorKind.NotFound, "Loan not found");
        AssertError(await ReturnAsync(loan.Id, reader, false), ErrorKind.AlreadyExists, "Loan has already been returned");
        await using var final = postgres.CreateContext();
        var finalLoan = await final.BorrowedBooks.AsNoTracking().SingleAsync();
        var persistedReturnTime = Assert.IsType<DateTimeOffset>(finalLoan.ReturnedAt);
        var resultReturnTime = Assert.IsType<DateTimeOffset>(returnedLoan.ReturnedAt);
        Assert.InRange(resultReturnTime - persistedReturnTime, TimeSpan.Zero, TimeSpan.FromMicroseconds(1));
        Assert.Equal(librarian, finalLoan.ReturnedByUserId);
        Assert.True((await final.Books.AsNoTracking().SingleAsync()).Available);
    }

    [Fact]
    public async Task LibrarianCanReturnLoanForDeactivatedReader_RecordsAudit()
    {
        var (reader, _, librarian, book) = await SeedAsync();
        var loan = await BorrowAsync(book, reader);
        var repository = postgres.CreateRepository(out var context);
        await using (context)
        {
            var deactivated = await repository.SetUserActiveStatusAsync(reader, librarian, false);
            Assert.True(deactivated.TryGetValue(out var value));
            Assert.IsType<Option<User>.Some>(value);
        }

        var result = await ReturnAsync(loan.Id, librarian, true);
        Assert.True(result.TryGetValue(out var returned));
        Assert.Equal(reader, returned.UserId);
        Assert.Equal(librarian, returned.ReturnedByUserId);
        Assert.NotNull(returned.ReturnedAt);
        await using var verify = postgres.CreateContext();
        Assert.False((await verify.Users.AsNoTracking().SingleAsync(u => u.Id == reader)).IsActive);
        var persisted = await verify.BorrowedBooks.AsNoTracking().SingleAsync();
        var persistedReturnTime = Assert.IsType<DateTimeOffset>(persisted.ReturnedAt);
        var resultReturnTime = Assert.IsType<DateTimeOffset>(returned.ReturnedAt);
        Assert.InRange(resultReturnTime - persistedReturnTime, TimeSpan.Zero, TimeSpan.FromMicroseconds(1));
        Assert.Equal(librarian, persisted.ReturnedByUserId);
        Assert.True((await verify.Books.AsNoTracking().SingleAsync()).Available);
    }

    [Fact]
    public async Task RetryingOldLoan_DoesNotReturnNewLoanOrChangeOldAudit()
    {
        var (reader, _, librarian, book) = await SeedAsync();
        var first = await BorrowAsync(book, reader);
        var result = await ReturnAsync(first.Id, reader, false);
        Assert.True(result.TryGetValue(out var returned));
        Assert.NotNull(returned.ReturnedAt);
        Assert.Equal(reader, returned.ReturnedByUserId);
        DateTimeOffset? originalReturnedAt;
        await using (var snapshot = postgres.CreateContext())
            originalReturnedAt = (await snapshot.BorrowedBooks.AsNoTracking().SingleAsync()).ReturnedAt;
        Assert.NotNull(originalReturnedAt);
        var second = await BorrowAsync(book, reader);
        Assert.NotEqual(first.Id, second.Id);

        AssertError(await ReturnAsync(first.Id, librarian, true), ErrorKind.AlreadyExists, "Loan has already been returned");
        await using var verify = postgres.CreateContext();
        var loans = await verify.BorrowedBooks.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.Equal(2, loans.Count);
        var oldLoan = Assert.Single(loans, l => l.Id == first.Id);
        Assert.Equal(reader, oldLoan.UserId);
        Assert.Equal(originalReturnedAt, oldLoan.ReturnedAt);
        Assert.Equal(reader, oldLoan.ReturnedByUserId);
        var activeLoan = Assert.Single(loans, l => l.Id == second.Id);
        Assert.Equal(reader, activeLoan.UserId);
        Assert.Null(activeLoan.ReturnedAt);
        Assert.Null(activeLoan.ReturnedByUserId);
        Assert.False((await verify.Books.AsNoTracking().SingleAsync()).Available);
    }

    [Fact]
    public async Task ReusedContext_WithStaleTrackedLoanAndBook_RefreshesBeforeReturning()
    {
        var (reader, other, librarian, book) = await SeedAsync();
        var first = await BorrowAsync(book, reader);
        var repository = postgres.CreateRepository(out var staleContext);
        await using (staleContext)
        {
            var trackedLoan = await staleContext.BorrowedBooks.SingleAsync(l => l.Id == first.Id);
            var trackedBook = await staleContext.Books.SingleAsync(b => b.Id == book);
            Assert.Null(trackedLoan.ReturnedAt);
            Assert.False(trackedBook.Available);
            var returned = await ReturnAsync(first.Id, librarian, true);
            Assert.True(returned.TryGetValue(out _));
            DateTimeOffset? originalReturnedAt;
            await using (var snapshot = postgres.CreateContext())
                originalReturnedAt = (await snapshot.BorrowedBooks.AsNoTracking().SingleAsync()).ReturnedAt;
            var second = await BorrowAsync(book, other);

            AssertError(await repository.ReturnLoanAsync(first.Id, reader, false), ErrorKind.AlreadyExists, "Loan has already been returned");
            await using var verify = postgres.CreateContext();
            var loans = await verify.BorrowedBooks.AsNoTracking().ToListAsync();
            Assert.Equal(2, loans.Count);
            var persistedFirst = Assert.Single(loans, l => l.Id == first.Id);
            Assert.Equal(originalReturnedAt, persistedFirst.ReturnedAt);
            Assert.Equal(librarian, persistedFirst.ReturnedByUserId);
            var persistedSecond = Assert.Single(loans, l => l.Id == second.Id);
            Assert.Null(persistedSecond.ReturnedAt);
            Assert.Null(persistedSecond.ReturnedByUserId);
            Assert.False((await verify.Books.AsNoTracking().SingleAsync()).Available);
        }
    }

    [Fact]
    public async Task ReusedContext_WithStaleBook_RefreshesBeforeSuccessfulReturn()
    {
        var (reader, _, _, book) = await SeedAsync();
        var repository = postgres.CreateRepository(out var staleContext);
        await using (staleContext)
        {
            var trackedBook = await staleContext.Books.SingleAsync(b => b.Id == book);
            Assert.True(trackedBook.Available);
            var loan = await BorrowAsync(book, reader);
            var result = await repository.ReturnLoanAsync(loan.Id, reader, false);
            Assert.True(result.TryGetValue(out var returned));
            Assert.Equal(reader, returned.ReturnedByUserId);
            await using var verify = postgres.CreateContext();
            var persisted = await verify.BorrowedBooks.AsNoTracking().SingleAsync();
            Assert.NotNull(persisted.ReturnedAt);
            Assert.Equal(reader, persisted.ReturnedByUserId);
            Assert.True((await verify.Books.AsNoTracking().SingleAsync()).Available);
        }
    }
}
