using Esox.SharpAndRusty.AspNetCore;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Controllers;

/// <summary>
/// Role-authorized catalogue CRUD and borrowing endpoints powered by <c>Esox.SharpAndRusty.AspNetCore</c>.
/// </summary>
[ApiController]
[Route("books")]
[Authorize]
[Produces("application/json")]
public sealed class BooksController(IBookService bookService) : ControllerBase
{
    /// <summary>View and optionally search or paginate the catalogue (Librarian &amp; Reader).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<BookResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ListBooks(
        [FromQuery] Option<string> search,
        CancellationToken ct,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null)
    {
        if (page is null && pageSize is null)
        {
            var result = await bookService.ListBooksAsync(search, ct);
            return result.ToActionResult();
        }

        var pagination = RequestValidators.ValidatePagination(page, pageSize);
        return await pagination.Match(
            async paging => (await bookService.ListBooksAsync(search, paging.Page, paging.PageSize, ct)).ToActionResult(),
            _ => Task.FromResult(pagination.ToActionResult()));
    }

    /// <summary>Get a single book by its ID (Librarian &amp; Reader).</summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(BookResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBookById(int id, CancellationToken ct)
    {
        var result = await bookService.GetBookByIdAsync(id, ct);
        return result.ToActionResult();
    }

    /// <summary>Add a new book to the catalogue (Librarian only).</summary>
    [HttpPost]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(BookResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateBook([FromBody] CreateBookRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateBook(request.Title, request.Author, request.YearOfPublication, request.Description);
        return await validation.Match(
            async data => (await bookService.CreateBookAsync(
                data.Title,
                data.Author,
                data.Description,
                data.YearOfPublication,
                ct)).ToCreatedResult(book => $"/books/{book.Id}"),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Update an existing book (Librarian only).</summary>
    [HttpPut("{id:int}")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(BookResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateBook(int id, [FromBody] UpdateBookRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateBook(request.Title, request.Author, request.YearOfPublication, request.Description);
        return await validation.Match(
            async data => (await bookService.UpdateBookAsync(
                id,
                data.Title,
                data.Author,
                data.Description,
                data.YearOfPublication,
                request.Version,
                ct)).ToActionResult(),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Delete a book that is not currently borrowed (Librarian only).</summary>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteBook(int id, CancellationToken ct)
    {
        var result = await bookService.DeleteBookAsync(id, ct);
        return result.ToNoContentResult();
    }

    /// <summary>Borrow a book as the logged-in reader (Reader only).</summary>
    [HttpPost("borrow")]
    [Authorize(Roles = "Reader")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(BorrowRecordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> BorrowBook([FromBody] BorrowBookRequest request, CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        if (!userIdResult.TryGetValue(out var userId))
        {
            return userIdResult.ToActionResult();
        }

        var validation = RequestValidators.ValidateBorrow(request);
        return await validation.Match(
            async data => (await bookService.BorrowBookAsync(data.BookId, userId, data.Days, ct))
                .ToActionResult(),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Get active borrowed books for the currently logged-in reader (Reader only).</summary>
    [HttpGet("my-borrowed")]
    [Authorize(Roles = "Reader")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(IReadOnlyList<BorrowedBookRowResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyBorrowedBooks(CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        return await userIdResult.Match(
            async userId => (await bookService.GetUserBorrowedBooksAsync(userId, ct)).ToActionResult(),
            _ => Task.FromResult(userIdResult.ToActionResult()));
    }

    /// <summary>Get active borrowed books for a specific user (Librarian only).</summary>
    [HttpGet("user/{id:int}/borrowed")]
    [Authorize(Roles = "Librarian")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(IReadOnlyList<BorrowedBookRowResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetUserBorrowedBooks(int id, CancellationToken ct)
    {
        var result = await bookService.GetUserBorrowedBooksAsync(id, ct);
        return result.ToActionResult();
    }

    /// <summary>Get all currently overdue books across all users (Librarian only).</summary>
    [HttpGet("overdue")]
    [Authorize(Roles = "Librarian")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(IReadOnlyList<OverdueBookRowResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOverdueBooks(CancellationToken ct)
    {
        var result = await bookService.GetOverdueBooksAsync(ct);
        return result.ToActionResult();
    }
}
