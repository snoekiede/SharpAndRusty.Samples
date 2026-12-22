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

    public async Task<Result<IReadOnlyList<BookResponse>, Error>> ListBooksAsync(
        Option<string> search,
        int? page,
        int? pageSize,
        CancellationToken ct = default)
    {
        return await repository.ListBooksAsync(search, page, pageSize, ct)
            .MapAsync(
                books => (IReadOnlyList<BookResponse>)books.Select(BookResponse.FromEntity).ToList(),
                ct);
    }

    public async Task<Result<BookResponse, Error>> GetBookByIdAsync(int id, CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(id, "book id")
            .BindAsync(validId => repository.FindBookByIdAsync(validId, ct))
            .BindAsync(option => option.ToResult(() => Error.New("Book not found", ErrorKind.NotFound)))
            .MapAsync(BookResponse.FromEntity);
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
        return await RequestValidators.ValidatePositiveId(id, "book id")
            .BindAsync(validId => repository.UpdateBookAsync(validId, title, author, description, yearOfPublication, expectedVersion, ct))
            .BindAsync(option => option.ToResult(() => Error.New("Book not found", ErrorKind.NotFound)))
            .MapAsync(BookResponse.FromEntity);
    }

    public async Task<Result<Unit, Error>> DeleteBookAsync(int id, CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(id, "book id")
            .BindAsync(validId => repository.SoftDeleteBookIfNotBorrowedAsync(validId, ct))
            .BindAsync(option => option.ToResult(() => Error.New("Book not found", ErrorKind.NotFound)))
            .MapAsync(_ => Unit.Value);
    }

    public async Task<Result<BorrowRecordResponse, Error>> BorrowBookAsync(
        int bookId,
        int userId,
        int days,
        CancellationToken ct = default)
    {
        var loanDays = days == 0 ? RequestValidators.DefaultLoanDays : days;
        var borrowed = await repository.BorrowBookAsync(bookId, userId, loanDays, ct);
        return borrowed
            .Inspect(rec => logger.LogInformation("Book {BookId} borrowed by user {UserId} until {DueDate}", rec.BookId, rec.UserId, rec.DueDate))
            .Map(BorrowRecordResponse.FromEntity);
    }

    public async Task<Result<ReturnRecordResponse, Error>> ReturnLoanAsync(
        int loanId,
        int actingUserId,
        bool isLibrarian,
        CancellationToken ct = default)
    {
        var returned = await RequestValidators.ValidatePositiveId(loanId, "loan id")
            .BindAsync(validId => repository.ReturnLoanAsync(validId, actingUserId, isLibrarian, ct));

        return returned
            .Inspect(rec => logger.LogInformation(
                "AUDIT: user {ActingUserId} recorded return of book {BookId} for reader {ReaderUserId} (loan {LoanId})",
                actingUserId, rec.BookId, rec.UserId, rec.Id))
            .Map(rec => ReturnRecordResponse.FromEntity(rec,
                isLibrarian ? "Book return recorded by librarian" : "Book returned successfully"));
    }

    public async Task<Result<IReadOnlyList<BorrowedBookRowResponse>, Error>> GetUserBorrowedBooksAsync(
        int userId,
        CancellationToken ct = default)
    {
        return await RequestValidators.ValidatePositiveId(userId, "user id")
            .BindAsync(validId => repository.GetUserBorrowedBooksAsync(validId, ct)
                .MapAsync(
                    rows => (IReadOnlyList<BorrowedBookRowResponse>)rows.Select(BorrowedBookRowResponse.FromRow).ToList(),
                    ct));
    }

    public async Task<Result<IReadOnlyList<OverdueBookRowResponse>, Error>> GetOverdueBooksAsync(CancellationToken ct = default)
    {
        return await repository.GetOverdueBooksAsync(ct)
            .MapAsync(
                rows => (IReadOnlyList<OverdueBookRowResponse>)rows.Select(OverdueBookRowResponse.FromRow).ToList(),
                ct);
    }
}
