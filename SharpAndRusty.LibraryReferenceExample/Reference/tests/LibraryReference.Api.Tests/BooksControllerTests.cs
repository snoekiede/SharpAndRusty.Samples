using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class BooksControllerTests
{
    private readonly Mock<ILibraryRepository> _repo = new();
    private readonly BooksController _controller;

    public BooksControllerTests()
    {
        var service = new BookService(_repo.Object, NullLogger<BookService>.Instance);
        _controller = new BooksController(service);
        SetAuthenticatedUser(userId: 2, role: "Reader");
    }

    private void SetAuthenticatedUser(int userId, string role)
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
    public async Task ListBooks_WithSearchOption_ReturnsMappedBooks()
    {
        var now = DateTimeOffset.UtcNow;
        var search = new Option<string>.Some("Rust");
        _repo.Setup(r => r.ListBooksAsync(search, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<Book>, Error>.Ok(
            [
                new Book { Id = 1, Title = "Programming Rust", Author = "Jim Blandy", Available = true, CreatedAt = now, UpdatedAt = now }
            ]));

        var actionResult = await _controller.ListBooks(search, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var books = Assert.IsAssignableFrom<IReadOnlyList<BookResponse>>(ok.Value);
        Assert.Single(books);
        Assert.Equal("Programming Rust", books[0].Title);
    }

    [Fact]
    public async Task ListBooks_WithPagination_CallsPaginatedRepositoryMethod()
    {
        var now = DateTimeOffset.UtcNow;
        var search = new Option<string>.None();
        _repo.Setup(r => r.ListBooksAsync(search, 2, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<Book>, Error>.Ok(
            [
                new Book { Id = 11, Title = "Page Two Book", Author = "Author", Available = true, CreatedAt = now, UpdatedAt = now }
            ]));

        var actionResult = await _controller.ListBooks(search, CancellationToken.None, page: 2, pageSize: 10);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var books = Assert.IsAssignableFrom<IReadOnlyList<BookResponse>>(ok.Value);
        Assert.Single(books);
        Assert.Equal(11, books[0].Id);
    }

    [Fact]
    public async Task ListBooks_WithInvalidPagination_ReturnsValidationProblem()
    {
        var actionResult = await _controller.ListBooks(new Option<string>.None(), CancellationToken.None, page: 0, pageSize: 500);

        var badRequest = Assert.IsType<BadRequestObjectResult>(actionResult);
        var problem = Assert.IsType<ValidationProblemDetails>(badRequest.Value);
        Assert.NotEmpty(problem.Errors);
        _repo.Verify(r => r.ListBooksAsync(It.IsAny<Option<string>>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateBook_WithValidPayload_Returns201Created()
    {
        SetAuthenticatedUser(1, "Librarian");
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.CreateBookAsync("Test Book", "Test Author", "Desc", 2026, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Book, Error>.Ok(new Book
            {
                Id = 42,
                Title = "Test Book",
                Author = "Test Author",
                Description = "Desc",
                YearOfPublication = 2026,
                Available = true,
                CreatedAt = now,
                UpdatedAt = now
            }));

        var actionResult = await _controller.CreateBook(
            new CreateBookRequest("Test Book", "Test Author", "Desc", 2026),
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(actionResult);
        Assert.Equal("/books/42", created.Location);
        var response = Assert.IsType<BookResponse>(created.Value);
        Assert.Equal(42, response.Id);
    }

    [Fact]
    public async Task CreateBook_WithMissingTitleAndAuthor_AccumulatesAllValidationErrors()
    {
        SetAuthenticatedUser(1, "Librarian");

        var actionResult = await _controller.CreateBook(
            new CreateBookRequest("", "   "),
            CancellationToken.None);

        var badRequest = Assert.IsType<BadRequestObjectResult>(actionResult);
        var problem = Assert.IsType<ValidationProblemDetails>(badRequest.Value);
        var allMessages = problem.Errors.SelectMany(kvp => kvp.Value).ToList();
        Assert.Contains(allMessages, m => m.Contains("title is required", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allMessages, m => m.Contains("author is required", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateAndUpdateBook_InvalidYearAndLength_ReturnValidationErrors(bool create)
    {
        SetAuthenticatedUser(1, "Librarian");
        var title = new string('x', 256);
        var result = create
            ? await _controller.CreateBook(new CreateBookRequest(title, "Author", YearOfPublication: 0), CancellationToken.None)
            : await _controller.UpdateBook(1, new UpdateBookRequest(title, "Author", YearOfPublication: 0), CancellationToken.None);

        var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsType<BadRequestObjectResult>(result).Value);
        var messages = problem.Errors.SelectMany(pair => pair.Value).ToArray();
        Assert.Contains(messages, message => message.Contains("title must be at most 255"));
        Assert.Contains(messages, message => message.Contains("publication year"));
        _repo.Verify(r => r.CreateBookAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
        _repo.Verify(r => r.UpdateBookAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<uint?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteBook_WhenAvailable_Returns204NoContent()
    {
        SetAuthenticatedUser(1, "Librarian");
        _repo.Setup(r => r.SoftDeleteBookIfNotBorrowedAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<int>, Error>.Ok(new Option<int>.Some(1)));

        var actionResult = await _controller.DeleteBook(1, CancellationToken.None);

        Assert.IsType<NoContentResult>(actionResult);
    }

    [Fact]
    public async Task DeleteBook_WhenCurrentlyBorrowed_Returns409Conflict()
    {
        SetAuthenticatedUser(1, "Librarian");
        _repo.Setup(r => r.SoftDeleteBookIfNotBorrowedAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<int>, Error>.Err(
                Error.New("Cannot delete a book that is currently borrowed", ErrorKind.AlreadyExists)));

        var actionResult = await _controller.DeleteBook(1, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(actionResult);
        Assert.Equal(StatusCodes.Status409Conflict, obj.StatusCode);
    }

    [Fact]
    public async Task BorrowBook_UsesAuthenticatedReaderIdAndDefaultsTo14Days()
    {
        var borrowedAt = DateTimeOffset.UnixEpoch;
        _repo.Setup(r => r.BorrowBookAsync(1, 2, 14, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BorrowedBook, Error>.Ok(new BorrowedBook
            {
                Id = 10,
                BookId = 1,
                UserId = 2,
                BorrowedAt = borrowedAt,
                DueDate = borrowedAt.AddDays(14),
                ReturnedAt = null
            }));

        var actionResult = await _controller.BorrowBook(new BorrowBookRequest(1, 0), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var record = Assert.IsType<BorrowRecordResponse>(ok.Value);
        Assert.Equal(2, record.UserId);
        Assert.Null(record.ReturnedAt);
        Assert.Equal(borrowedAt.AddDays(14), record.DueDate);
        _repo.Verify(r => r.BorrowBookAsync(1, 2, 14, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetOverdueBooks_ReturnsOverdueItems()
    {
        SetAuthenticatedUser(1, "Librarian");
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.GetOverdueBooksAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<OverdueBookRow>, Error>.Ok(
            [
                new OverdueBookRow(1, 1, 2, now.AddDays(-30), now.AddDays(-2), null, "Overdue Book", "Author 1", "John Doe", "john@example.com")
            ]));

        var actionResult = await _controller.GetOverdueBooks(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var items = Assert.IsAssignableFrom<IReadOnlyList<OverdueBookRowResponse>>(ok.Value);
        Assert.Single(items);
        Assert.Equal("John Doe", items[0].FullName);
    }
}
