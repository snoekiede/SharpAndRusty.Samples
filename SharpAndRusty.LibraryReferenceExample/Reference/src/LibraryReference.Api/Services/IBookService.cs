using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;

namespace LibraryReference.Api.Services;

public interface IBookService
{
    Task<Result<IReadOnlyList<BookResponse>, Error>> ListBooksAsync(Option<string> search, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BookResponse>, Error>> ListBooksAsync(Option<string> search, int? page, int? pageSize, CancellationToken ct = default);
    Task<Result<BookResponse, Error>> GetBookByIdAsync(int id, CancellationToken ct = default);
    Task<Result<BookResponse, Error>> CreateBookAsync(string title, string author, string? description, int? yearOfPublication, CancellationToken ct = default);
    Task<Result<BookResponse, Error>> UpdateBookAsync(int id, string title, string author, string? description, int? yearOfPublication, uint? expectedVersion, CancellationToken ct = default);
    Task<Result<Unit, Error>> DeleteBookAsync(int id, CancellationToken ct = default);

    Task<Result<BorrowRecordResponse, Error>> BorrowBookAsync(int bookId, int userId, int days, CancellationToken ct = default);
    Task<Result<ReturnRecordResponse, Error>> ReturnLoanAsync(int loanId, int actingUserId, bool isLibrarian, CancellationToken ct = default);
    Task<Result<IReadOnlyList<BorrowedBookRowResponse>, Error>> GetUserBorrowedBooksAsync(int userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<OverdueBookRowResponse>, Error>> GetOverdueBooksAsync(CancellationToken ct = default);
}
