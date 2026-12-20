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
    /// <summary>View and optionally search the catalogue (Librarian &amp; Reader).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<BookResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> ListBooks([FromQuery] Option<string> search, CancellationToken ct)
    {
        var result = await bookService.ListBooksAsync(search, ct);
        return result.ToActionResult();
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
        var validation = RequestValidators.ValidateBook(request.Title, request.Author, request.YearOfPublication);
        return await validation.Match(
            async data => (await bookService.CreateBookAsync(
                data.Title,
                data.Author,
                request.Description,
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
        var validation = RequestValidators.ValidateBook(request.Title, request.Author, request.YearOfPublication);
        return await validation.Match(
            async data => (await bookService.UpdateBookAsync(
                id,
                data.Title,
                data.Author,
                request.Description,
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
        if (userIdResult.IsFailure)
        {
            return userIdResult.ToActionResult();
        }

        var userId = userIdResult.UnwrapOr(0);
        var validation = RequestValidators.ValidateBorrow(request);
        return await validation.Match(
            async data => (await bookService.BorrowBookAsync(data.BookId, userId, data.Days, ct))
                .ToActionResult(),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Return a borrowed book as the logged-in reader (Reader only).</summary>
    [HttpPost("return")]
    [Authorize(Roles = "Reader")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(ReturnRecordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReturnBook([FromBody] ReturnBookRequest request, CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.ToActionResult();
        }

        var userId = userIdResult.UnwrapOr(0);
        var validation = RequestValidators.ValidateReturn(request);
        return await validation.Match(
            async bookId => (await bookService.ReturnBookAsync(bookId, userId, ct))
                .ToActionResult(),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>
    /// Record the return of a book on behalf of a reader (Librarian only). Works even if the reader has been
    /// deactivated or deleted, so a loan can never leave a book permanently unavailable. The librarian is stored
    /// on the loan as <c>ReturnedByUserId</c> and written to the audit log.
    /// </summary>
    [HttpPost("{bookId:int}/return-for/{userId:int}")]
    [Authorize(Roles = "Librarian")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(ReturnRecordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReturnBookOnBehalf(int bookId, int userId, CancellationToken ct)
    {
        var librarianIdResult = User.GetCurrentUserId();
        if (librarianIdResult.IsFailure)
        {
            return librarianIdResult.ToActionResult();
        }

        var librarianId = librarianIdResult.UnwrapOr(0);
        var validation = RequestValidators.ValidateReturnOnBehalf(bookId, userId);
        return await validation.Match(
            async data => (await bookService.ReturnBookOnBehalfAsync(data.BookId, data.ReaderUserId, librarianId, ct))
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
