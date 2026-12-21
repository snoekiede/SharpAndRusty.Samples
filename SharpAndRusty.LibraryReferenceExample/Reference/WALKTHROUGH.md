# Borrowing a book: request walkthrough

This trace follows the current `POST /books/borrow` implementation. It assumes the API and PostgreSQL are running, an initial librarian exists, a reader has registered, and the reader has a valid token. See the [startup guide](README.md#running-with-net-aspire) and [concurrency strategy](README.md#concurrency-strategy).

```mermaid
sequenceDiagram
    actor Reader
    participant API as BooksController
    participant V as RequestValidators
    participant S as BookService
    participant R as EfLibraryRepository
    participant DB as PostgreSQL
    Reader->>API: POST /books/borrow with reader JWT
    Note over API: Authentication, account revalidation, Reader role authorization
    API->>V: ValidateBorrow(bookId, days)
    alt Invalid input
        V-->>API: Validation errors
        API-->>Reader: 400 ValidationProblemDetails
    else Valid input
        API->>S: BorrowBookAsync(bookId, userId, days, ct)
        S->>R: BorrowBookAsync(bookId, userId, loanDays, ct)
        R->>DB: Begin transaction
        R->>DB: Lock book FOR UPDATE
        R->>DB: User FOR SHARE
        R->>DB: Insert loan and update book
        R->>DB: Save changes
        alt Success
            R->>DB: Commit
            R-->>S: Ok(BorrowedBook)
            S-->>API: Ok(BorrowRecordResponse)
            API-->>Reader: 200 borrow record
        else Expected error or handled database failure
            R->>DB: Roll back
            R-->>S: Err(Error)
            S-->>API: Err(Error)
            API-->>Reader: ProblemDetails
        end
    end
```

The diagram summarizes the normal transaction and explicitly handled error paths. A missing or unavailable book is detected before the user lock. Unexpected exceptions and cancellation do not necessarily follow the displayed explicit error branch; transaction disposal and the configured middleware also participate in failure handling.

## 1. HTTP and authorization

[`BooksController.BorrowBook`](src/LibraryReference.Api/Controllers/BooksController.cs) is `POST /books/borrow` and requires the `Reader` role. Authentication validates the JWT and `JwtAccountValidator` rechecks the account before authorization. The controller obtains the current user ID from the principal, not the request body. With `Content-Type: application/json`, a request body has this shape:

```json
{"bookId": 1, "days": 14}
```

`days` is optional and defaults to zero in `BorrowBookRequest`. Zero means the default of 14 days; negative values and nonpositive book IDs are invalid. ASP.NET Core can reject malformed JSON or incompatible types before the controller runs. No frontend-only check replaces server authorization or validation.

## 2. Validation and application service

`RequestValidators.ValidateBorrow` combines the book ID and loan-duration validations with `ValidationExtensions.Apply`. The controller uses `Match`: invalid results become validation responses, while valid values and the request cancellation token are passed to `BookService.BorrowBookAsync`. The service delegates the transaction to `ILibraryRepository.BorrowBookAsync`, logs successful borrows with `Inspect`, and maps the resulting entity with `BorrowRecordResponse.FromEntity`. It preserves the repository error instead of turning a failed operation into a response record.

For a separate example of `Result`, `Option`, `BindAsync`, `ToResult`, and `MapAsync` composition, see [`BookService.GetBookByIdAsync`](src/LibraryReference.Api/Services/BookService.cs) and the [examples](../README.md#old-patterns-vs-sharpandrusty-patterns). `Validation` is useful for independent errors; this borrow transaction stays imperative so lock acquisition and rollback are explicit.

## 3. PostgreSQL transaction

[`EfLibraryRepository.BorrowBookAsync`](src/LibraryReference.Api/Data/Repositories/EfLibraryRepository.cs) executes within EF Core's execution strategy and begins a transaction. It:

1. Selects the non-deleted book with `SELECT *, xmin ... FOR UPDATE`, using `ExecuteSafeAsync` and `SingleOrNoneAsync`. A missing book returns `NotFound`; an unavailable one returns `AlreadyExists`.
2. Selects the non-deleted user with `FOR SHARE`, after the book lock, and checks that the account is active. The shared lock conflicts with the exclusive lock used by deletion/deactivation. Missing or deactivated users produce domain errors.
3. Captures one `TimeProvider` instant, adds a `BorrowedBook`, sets the due date to that instant plus the requested days, marks the book unavailable, and updates its timestamp.
4. Calls `SaveChangesSafeAsync`. On a handled save failure it rolls back and maps the database error; on success it commits and returns the loan.

The partial unique index `idx_one_active_borrow_per_book` on `book_id WHERE returned_at IS NULL` provides a database backstop against multiple active loans. The row lock coordinates the availability check and update with other repository operations; the separate index enforces the loan invariant even if a writer bypasses the repository. Neither constraint alone guarantees that arbitrary direct database writes keep the denormalized `available` flag in sync.

## 4. Error mapping and HTTP response

[`DbErrorMapper`](src/LibraryReference.Api/Data/DbErrorMapper.cs) translates recognized unique violations for the active-loan and active-email indexes and EF concurrency conflicts to `ErrorKind.AlreadyExists`; other database errors are converted with operation context. The service passes errors through, and the controller calls `ToActionResult()` on the result. A successful borrow returns 200 with `id`, `bookId`, `userId`, `borrowedAt`, `dueDate`, and `returnedAt`; an unavailable book is a 409 and a missing book is a 404. Authentication and authorization can reject a request before this path. Unexpected exceptions are handled by the configured result middleware.

`CancellationToken` flows from the controller through the service to the repository and its database calls. See the [tests and CI instructions](README.md#running-tests) for unit tests and real-PostgreSQL concurrency tests.
