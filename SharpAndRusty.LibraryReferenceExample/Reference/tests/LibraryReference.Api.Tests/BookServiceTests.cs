using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class BookServiceTests
{
    private readonly Mock<ILibraryRepository> _repository = new();
    private BookService CreateService() => new(_repository.Object, NullLogger<BookService>.Instance);

    [Theory]
    [InlineData(2, false)]
    [InlineData(9, true)]
    public async Task ReturnLoanAsync_MapsAuditAndPassesActorRoleAndToken(int actorId, bool isLibrarian)
    {
        using var source = new CancellationTokenSource();
        var loan = new BorrowedBook { Id = 17, BookId = 3, UserId = 2, ReturnedByUserId = actorId, ReturnedAt = DateTimeOffset.UtcNow };
        _repository.Setup(r => r.ReturnLoanAsync(17, actorId, isLibrarian, source.Token))
            .ReturnsAsync(Result<BorrowedBook, Error>.Ok(loan));

        var result = await CreateService().ReturnLoanAsync(17, actorId, isLibrarian, source.Token);

        Assert.True(result.TryGetValue(out var response));
        Assert.Equal(17, response.Id);
        Assert.Equal(3, response.BookId);
        Assert.Equal(2, response.UserId);
        Assert.Equal(actorId, response.ReturnedByUserId);
        _repository.Verify(r => r.ReturnLoanAsync(17, actorId, isLibrarian, source.Token), Times.Once);
    }

    [Theory]
    [InlineData(ErrorKind.NotFound, "Loan not found")]
    [InlineData(ErrorKind.AlreadyExists, "Loan has already been returned")]
    public async Task ReturnLoanAsync_PreservesRepositoryError(ErrorKind kind, string message)
    {
        var expected = Error.New(message, kind);
        _repository.Setup(r => r.ReturnLoanAsync(17, 2, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BorrowedBook, Error>.Err(expected));

        var result = await CreateService().ReturnLoanAsync(17, 2, false);

        Assert.True(result.TryGetError(out var error));
        Assert.Same(expected, error);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(7, 7)]
    public async Task BorrowBookAsync_UsesRequestedOrDefaultLoanDuration(int days, int expectedDays)
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        using var source = new CancellationTokenSource();
        _repository.Setup(r => r.BorrowBookAsync(1, 2, expectedDays, source.Token))
            .ReturnsAsync(Result<BorrowedBook, Error>.Ok(new BorrowedBook { BookId = 1, UserId = 2, BorrowedAt = now, DueDate = now.AddDays(expectedDays) }));

        var result = await CreateService().BorrowBookAsync(1, 2, days, source.Token);

        Assert.True(result.TryGetValue(out var response));
        Assert.Equal(now.AddDays(expectedDays), response.DueDate);
        _repository.Verify(r => r.BorrowBookAsync(1, 2, expectedDays, source.Token), Times.Once);
    }

    [Fact]
    public async Task GetBookByIdAsync_InvalidId_DoesNotCallRepository()
    {
        var result = await CreateService().GetBookByIdAsync(0);

        Assert.True(result.TryGetError(out var error));
        Assert.Equal(ErrorKind.InvalidInput, error.Kind);
        Assert.Equal("book id must be a positive integer", error.Message);
        _repository.Verify(r => r.FindBookByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetBookByIdAsync_Found_MapsBookAndPassesToken()
    {
        using var source = new CancellationTokenSource();
        var book = new Book { Id = 42, Title = "Title", Author = "Author", Version = 3 };
        _repository.Setup(r => r.FindBookByIdAsync(42, source.Token))
            .ReturnsAsync(Result<Option<Book>, Error>.Ok(new Option<Book>.Some(book)));

        var result = await CreateService().GetBookByIdAsync(42, source.Token);

        Assert.True(result.TryGetValue(out var response));
        Assert.Equal(42, response.Id);
        Assert.Equal("Title", response.Title);
        Assert.Equal("Author", response.Author);
        Assert.Equal((uint)3, response.Version);
        _repository.Verify(r => r.FindBookByIdAsync(42, source.Token), Times.Once);
    }

    [Fact]
    public async Task GetBookByIdAsync_NotFound_ReturnsNotFoundError()
    {
        _repository.Setup(r => r.FindBookByIdAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<Book>, Error>.Ok(new Option<Book>.None()));

        var result = await CreateService().GetBookByIdAsync(42);

        Assert.True(result.TryGetError(out var error));
        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal("Book not found", error.Message);
    }

    [Fact]
    public async Task GetBookByIdAsync_RepositoryError_IsPreserved()
    {
        var expected = Error.New("Database unavailable", ErrorKind.Other);
        _repository.Setup(r => r.FindBookByIdAsync(42, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<Book>, Error>.Err(expected));

        var result = await CreateService().GetBookByIdAsync(42);

        Assert.True(result.TryGetError(out var error));
        Assert.Same(expected, error);
    }

    [Fact]
    public async Task GetBookByIdAsync_InvalidIdAndCanceledToken_ReturnsValidationError()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var result = await CreateService().GetBookByIdAsync(0, source.Token);

        Assert.True(result.TryGetError(out var error));
        Assert.Equal(ErrorKind.InvalidInput, error.Kind);
        _repository.Verify(r => r.FindBookByIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UpdateBookAsync_Found_MapsBook()
    {
        var book = new Book { Id = 42, Title = "Updated", Author = "Author", Version = 4 };
        _repository.Setup(r => r.UpdateBookAsync(42, "Updated", "Author", null, null, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<Book>, Error>.Ok(new Option<Book>.Some(book)));

        var result = await CreateService().UpdateBookAsync(42, "Updated", "Author", null, null, 3);

        Assert.True(result.TryGetValue(out var response));
        Assert.Equal(42, response.Id);
        Assert.Equal("Updated", response.Title);
        Assert.Equal((uint)4, response.Version);
    }

    [Fact]
    public async Task UpdateBookAsync_NotFound_ReturnsNotFoundError()
    {
        _repository.Setup(r => r.UpdateBookAsync(42, "Title", "Author", null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<Book>, Error>.Ok(new Option<Book>.None()));

        var result = await CreateService().UpdateBookAsync(42, "Title", "Author", null, null, null);

        Assert.True(result.TryGetError(out var error));
        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal("Book not found", error.Message);
    }

    [Fact]
    public async Task UpdateBookAsync_RepositoryError_IsPreserved()
    {
        var expected = Error.New("Update conflict", ErrorKind.AlreadyExists);
        _repository.Setup(r => r.UpdateBookAsync(42, "Title", "Author", null, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<Book>, Error>.Err(expected));

        var result = await CreateService().UpdateBookAsync(42, "Title", "Author", null, null, null);

        Assert.True(result.TryGetError(out var error));
        Assert.Same(expected, error);
    }
}
