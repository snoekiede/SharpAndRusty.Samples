using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Validation;

namespace LibraryReference.Api.Services;

/// <summary>
/// Railway-oriented book and borrowing service using <see cref="Result{T, E}"/> and <see cref="Option{T}"/>.
/// </summary>
public sealed class BookService(
    ILibraryRepository repository,
    ILogger<BookService> logger) : IBookService
{
    public async Task<Result<IReadOnlyList<BookResponse>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default)
    {
        return await repository.ListBooksAsync(search, ct)
            .MapAsync(
                books => (IReadOnlyList<BookResponse>)books.Select(BookResponse.FromEntity).ToList(),
                ct);
    }

    public async Task<Result<BookResponse, Error>> GetBookByIdAsync(int id, CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(id, "book id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, BookResponse>(_ => null!);
        }

        var found = await repository.FindBookByIdAsync(id, ct);
        return found.Bind(option => option switch
        {
            Option<Book>.Some(var book) => Result<BookResponse, Error>.Ok(BookResponse.FromEntity(book)),
            _ => Result<BookResponse, Error>.Err(Error.New("Book not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<BookResponse, Error>> CreateBookAsync(
        string title,
        string author,
        string? description,
        int? yearOfPublication,
        CancellationToken ct = default)
    {
        var result = await repository.CreateBookAsync(title, author, description, yearOfPublication, ct);
        return result
            .Inspect(book => logger.LogInformation("Book created: {BookId} ({Title})", book.Id, book.Title))
            .InspectErr(err => logger.LogError("Unable to create book: {Error}", err.GetFullMessage()))
            .Map(BookResponse.FromEntity);
    }

    public async Task<Result<BookResponse, Error>> UpdateBookAsync(
        int id,
        string title,
        string author,
        string? description,
        int? yearOfPublication,
        uint? expectedVersion,
        CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(id, "book id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, BookResponse>(_ => null!);
        }

        var updated = await repository.UpdateBookAsync(id, title, author, description, yearOfPublication, expectedVersion, ct);
        return updated.Bind(option => option switch
        {
            Option<Book>.Some(var book) => Result<BookResponse, Error>.Ok(BookResponse.FromEntity(book)),
            _ => Result<BookResponse, Error>.Err(Error.New("Book not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<Unit, Error>> DeleteBookAsync(int id, CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(id, "book id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, Unit>(_ => Unit.Value);
        }

        var deleted = await repository.SoftDeleteBookIfNotBorrowedAsync(id, ct);
        return deleted.Bind(option => option switch
        {
            Option<int>.Some => Result.Ok(),
            _ => Result<Unit, Error>.Err(Error.New("Book not found", ErrorKind.NotFound))
        });
    }

    public async Task<Result<BorrowRecordResponse, Error>> BorrowBookAsync(
        int bookId,
        int userId,
        int days,
        CancellationToken ct = default)
    {
        var loanDays = days == 0 ? RequestValidators.DefaultLoanDays : days;
        var dueDate = DateTimeOffset.UtcNow.AddDays(loanDays);

        var borrowed = await repository.BorrowBookAsync(bookId, userId, dueDate, ct);
        return borrowed
            .Inspect(rec => logger.LogInformation("Book {BookId} borrowed by user {UserId} until {DueDate}", rec.BookId, rec.UserId, rec.DueDate))
            .Map(BorrowRecordResponse.FromEntity);
    }

    public async Task<Result<ReturnRecordResponse, Error>> ReturnBookAsync(
        int bookId,
        int userId,
        CancellationToken ct = default)
    {
        var returned = await repository.ReturnBookAsync(bookId, userId, ct);
        return returned
            .Inspect(rec => logger.LogInformation("Book {BookId} returned by user {UserId}", rec.BookId, rec.UserId))
            .Map(rec => ReturnRecordResponse.FromEntity(rec, "Book returned successfully"));
    }

    public async Task<Result<ReturnRecordResponse, Error>> ReturnBookOnBehalfAsync(
        int bookId,
        int readerUserId,
        int librarianUserId,
        CancellationToken ct = default)
    {
        var returned = await repository.ReturnBookOnBehalfAsync(bookId, readerUserId, librarianUserId, ct);
        return returned
            .Inspect(rec => logger.LogInformation(
                "AUDIT: librarian {LibrarianUserId} recorded the return of book {BookId} on behalf of reader {ReaderUserId} (loan {LoanId})",
                librarianUserId, rec.BookId, rec.UserId, rec.Id))
            .Map(rec => ReturnRecordResponse.FromEntity(rec, "Book return recorded by librarian"));
    }

    public async Task<Result<IReadOnlyList<BorrowedBookRowResponse>, Error>> GetUserBorrowedBooksAsync(
        int userId,
        CancellationToken ct = default)
    {
        var idResult = RequestValidators.ValidatePositiveId(userId, "user id");
        if (idResult.IsFailure)
        {
            return idResult.Map<int, Error, IReadOnlyList<BorrowedBookRowResponse>>(_ => []);
        }

        return await repository.GetUserBorrowedBooksAsync(userId, ct)
            .MapAsync(
                rows => (IReadOnlyList<BorrowedBookRowResponse>)rows.Select(BorrowedBookRowResponse.FromRow).ToList(),
                ct);
    }

    public async Task<Result<IReadOnlyList<OverdueBookRowResponse>, Error>> GetOverdueBooksAsync(CancellationToken ct = default)
    {
        return await repository.GetOverdueBooksAsync(ct)
            .MapAsync(
                rows => (IReadOnlyList<OverdueBookRowResponse>)rows.Select(OverdueBookRowResponse.FromRow).ToList(),
                ct);
    }
}
