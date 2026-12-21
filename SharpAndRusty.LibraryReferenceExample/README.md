# SharpAndRusty.LibraryReferenceExample

A .NET 10 and .NET Aspire library application demonstrating Esox.SharpAndRusty with PostgreSQL, EF Core, Swagger, and a React and TypeScript frontend. It explores ideas from *Building Production Web APIs with Go* in C#; it is an educational example, not a claim of feature parity or deployment readiness.

For prerequisites, first-run steps, secrets, database recovery, and CI commands, see the [application guide](Reference/README.md). Follow a request through the code in the [borrowing walkthrough](Reference/WALKTHROUGH.md).

---

## Application Overview

See the [return workflow](Reference/README.md#return-workflow) for the loan-ID endpoint, authorization, and locking details.

### Features

- **Initial Setup & Role-Based Authentication (JWT Bearer)**
  - On first launch against an empty database, the app automatically presents an **Initial Librarian Setup** form (`GET /auth/status`, `POST /auth/setup`).
  - Users sign in with email and a password verified against a salted ASP.NET Core Identity `PasswordHasher<User>` hash, and have one of two roles: `Librarian` or `Reader`. Passwords are not reversibly encrypted.
  - **Librarians** can:
    - View and search the catalogue (`GET /books?search=...`)
    - Add and edit books (`POST /books`, `PUT /books/{id}`)
    - Delete books **only when they are not currently borrowed** (`DELETE /books/{id}` — guarded with a PostgreSQL row lock)
    - View all users and their complete loan histories (`GET /users`, `GET /users/{id}/history`)
    - Add new librarians (`POST /users/librarians`)
    - Delete librarians or readers — **never themselves**, and **at least one librarian must always remain** (`DELETE /users/{id}`)
    - Activate and deactivate user accounts (`POST /users/{id}/activate`, `POST /users/{id}/deactivate`)
    - View overdue books (`GET /books/overdue`) and send reminder messages to readers (`POST /reminders`)
    - Record a return for a reader, including a deactivated reader (`POST /loans/{loanId}/return`)
  - **Readers** can:
    - Register an account (`POST /auth/register`) and sign in (`POST /auth/login`)
    - View and search the catalogue (`GET /books?search=...`)
    - Borrow available books (`POST /books/borrow`) and return their own loans (`POST /loans/{loanId}/return`)
    - View their active loans and complete loan history (`GET /books/my-borrowed`, `GET /users/me/history`)
    - See overdue reminder messages immediately upon logging in and mark them as read (`GET /reminders/my`, `POST /reminders/{id}/read`)
- **Seed catalogue**
  - On startup, `DatabaseInitializer.MigrateDatabaseAsync()` applies EF Core migrations and, if the books table is empty, attempts to seed the embedded 500-book computer science and mathematics catalogue. It does not create users; a new database starts with the initial librarian setup flow.
- **Persistence and API**
  - Borrowing uses PostgreSQL transactions, book row locks, and the partial unique index `idx_one_active_borrow_per_book` (`WHERE returned_at IS NULL`).
  - Soft deletes preserve user and book rows; `idx_unique_active_user_email` (`WHERE deleted_at IS NULL`) allows reuse of soft-deleted users' email addresses.
  - EF Core entities and public contracts are separate.
  - Swagger UI at `/swagger` with JWT Bearer **Authorize** support, plus `/health/live` and `/health/ready` health endpoints.

### Project Structure

```text
SharpAndRusty.LibraryReferenceExample/
├── README.md                                  # This file
└── Reference/
    ├── LibraryReference.slnx                  # .NET solution file
    ├── .editorconfig                          # ESOX1001–ESOX1004 Roslyn analyzer rules
    ├── src/
    │   ├── LibraryReference.AppHost/          # .NET Aspire orchestrator (PostgreSQL, pgAdmin, API, Vite web app)
    │   ├── LibraryReference.ServiceDefaults/  # OpenTelemetry, resilience, service discovery, health checks
    │   ├── LibraryReference.Api/              # ASP.NET Core Web API + EF Core + Swagger + SharpAndRusty
    │   └── LibraryReference.Web/              # React + TypeScript + Vite frontend
    └── tests/
        └── LibraryReference.Api.Tests/        # xUnit unit and PostgreSQL integration tests
```

---

## Old Patterns vs. SharpAndRusty Patterns

This reference application deliberately replaces common imperative/exception-driven .NET idioms with explicit, composable patterns from the **Esox.SharpAndRusty** ecosystem.

### 1. Expected Failures: Exceptions vs. `Result<T, Error>`

The following is the implementation of `BookService.GetBookByIdAsync` (`Result<T, Error>` composition):
```csharp
public async Task<Result<BookResponse, Error>> GetBookByIdAsync(int id, CancellationToken ct = default)
{
    return await RequestValidators.ValidatePositiveId(id, "book id")
        .BindAsync(validId => repository.FindBookByIdAsync(validId, ct))
        .BindAsync(option => option.ToResult(() => Error.New("Book not found", ErrorKind.NotFound)))
        .MapAsync(BookResponse.FromEntity);
}
```
`ToResult` creates the not-found error only when the option is empty. Validation and repository errors flow through unchanged, while successful values are mapped to responses. The cancellation token is passed to the repository. This example represents expected errors explicitly; it does not eliminate all exceptions or describe every failure mode.

---

### 2. Missing Values & EF Core Queries: `null` vs. `Option<T>` & `ExecuteSafeAsync`

The repository distinguishes an absent row from a query failure using `Esox.SharpAndRusty.EntityFrameworkCore`:
```csharp
public async Task<Result<Option<Book>, Error>> FindBookByIdAsync(int id, CancellationToken ct = default)
{
    var result = await dbContext.ExecuteSafeAsync(
        (ctx, token) => ctx.Books
            .AsNoTracking()
            .Where(b => b.Id == id && b.DeletedAt == null)
            .SingleOrNoneAsync(token),
        ct);

    return result.MapError(err => DbErrorMapper.ToDomainError(err, $"Unable to fetch book {id}"));
}
```
- `SingleOrNoneAsync` cleanly separates *"query succeeded, row absent"* (`Ok(None)`) from *"database failed"* (`Err(DbError)`).
- `SaveChangesSafeAsync` captures `DbUpdateException` / `DbException` into `DbError`, where `DbErrorMapper` translates PostgreSQL unique constraint `23505` (duplicate active email or double-borrowing) directly into `ErrorKind.AlreadyExists` -> HTTP `409 Conflict`.

---

### 3. Input Validation: Fail-Fast `if` Chains vs. Applicative `Validation<T, Error>`

`RequestValidators.ValidateNewAccount` combines independent field checks using `Validation<T, Error>` and `Apply`:
```csharp
public static Validation<(string FullName, string Email, string Password), Error> ValidateNewAccount(
    string? fullName, string? email, string? password) =>
    ValidationExtensions.Apply(
        ValidateColumn(fullName, "full name"),
        ValidateEmail(email),
        ValidatePassword(password),
        static (validName, validEmail, validPassword) => (validName, validEmail, validPassword));
```
All independent fields are validated in one pass, and `validation.ToActionResult()` automatically returns a standardized RFC 7807 `ValidationProblemDetails` (`400 Bad Request`) containing **every** error at once. Titles, authors, names, and email addresses are limited to 255 Unicode characters after trimming; email addresses are syntax-checked, and optional publication years must be between 1 and 9999 (future years are allowed). Passwords are never trimmed. Optional reminder book IDs must be positive and reference a non-deleted book.

ASP.NET Core rejects missing bodies, malformed JSON, and incompatible JSON types before invoking controllers, returning `application/problem+json` validation details. Application-level validation remains in SharpAndRusty. Loan and overdue calculations use an injected `TimeProvider` (the system clock in production).

---

### 4. Optional Query Parameters: Nullable Strings vs. `Option<T>` Model Binding

The books controller uses the ASP.NET Core integration for the optional search query:
```csharp
[HttpGet]
public async Task<IActionResult> ListBooks([FromQuery] Option<string> search, CancellationToken ct)
{
    var result = await bookService.ListBooksAsync(search, ct);
    return result.ToActionResult();
}
```
`AddSharpAndRusty()` registers `OptionModelBinder`, binding missing query parameters cleanly to `Option<string>.None` without triggering nullable validation errors.

---

### 5. HTTP Controllers: Manual Status-Code Branching vs. Automatic `ToActionResult()`

The controller converts the result of a delete operation to an HTTP response:
```csharp
[HttpDelete("{id:int}")]
[Authorize(Roles = "Librarian")]
public async Task<IActionResult> DeleteBook(int id, CancellationToken ct)
{
    var result = await bookService.DeleteBookAsync(id, ct);
    return result.ToNoContentResult();
}
```
The ASP.NET Core integration maps domain errors to `ProblemDetails`; for example, `NotFound` maps to 404 and `AlreadyExists` to 409. Controllers also handle some cases explicitly: invalid login credentials and an invalid setup secret return 401. Development and production result middleware handle unexpected exceptions.

---

### 6. Compile-Time Discipline: Silent Ignored Errors vs. Roslyn Analyzers

With `Esox.SharpAndRusty.Analyzers` configured in `.editorconfig`:
```ini
dotnet_diagnostic.ESOX1001.severity = error
dotnet_diagnostic.ESOX1002.severity = error
dotnet_diagnostic.ESOX1003.severity = error
dotnet_diagnostic.ESOX1004.severity = warning
```
The configured analyzers flag supported ignored-result and default-initialization patterns as errors; `ESOX1004` remains a warning. They do not prove that every error is handled correctly.

---

## Trade-offs

Explicit results make expected failures visible in signatures, and applicative validation can report independent field errors together. They do not replace exception handling, authorization, database constraints, or integration tests. Transactional code remains imperative where explicit locking, rollback, and commit make the sequence clearer.

---

## Running and testing

Follow the [first-run instructions](Reference/README.md#running-with-net-aspire) before starting the AppHost: both Aspire secret parameters must be supplied. The same guide covers [tests and CI](Reference/README.md#running-tests), and [safe development database recovery](Reference/README.md#database-migration-baseline). Recreating the PostgreSQL volume destroys its data.
