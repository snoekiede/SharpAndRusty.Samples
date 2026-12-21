# SharpAndRusty.LibraryReferenceExample

A full-stack **.NET 10 + .NET Aspire** reference application demonstrating the **Esox.SharpAndRusty** NuGet ecosystem (`Esox.SharpAndRusty`, `Esox.SharpAndRusty.EntityFrameworkCore`, `Esox.SharpAndRusty.AspNetCore`, and `Esox.SharpAndRusty.Analyzers`) alongside **PostgreSQL**, **EF Core**, **Swagger / OpenAPI**, and a **React + TypeScript** frontend.

Inspired by the architecture and production-hardening progression of *Building Production Web APIs with Go*, this application translates those principles into idiomatic, functional-first C#.

---

## Application Overview

### Features

- **Initial Setup & Role-Based Authentication (JWT Bearer)**
  - On first launch against an empty database, the app automatically presents an **Initial Librarian Setup** form (`GET /auth/status`, `POST /auth/setup`).
  - Users log in with their **email address** and **password (encrypted with 2048-bit RSA OAEP-SHA256)** and have a **full name** and one of two roles: `Librarian` or `Reader`.
  - **Librarians** can:
    - View and search the catalogue (`GET /books?search=...`)
    - Add and edit books (`POST /books`, `PUT /books/{id}`)
    - Delete books **only when they are not currently borrowed** (`DELETE /books/{id}` — guarded with a PostgreSQL row lock)
    - View all users and their complete loan histories (`GET /users`, `GET /users/{id}/history`)
    - Add new librarians (`POST /users/librarians`)
    - Delete librarians or readers — **never themselves**, and **at least one librarian must always remain** (`DELETE /users/{id}`)
    - Activate and deactivate user accounts (`POST /users/{id}/activate`, `POST /users/{id}/deactivate`)
    - View overdue books (`GET /books/overdue`) and send reminder messages to readers (`POST /reminders`)
  - **Readers** can:
    - Register an account (`POST /auth/register`) and sign in (`POST /auth/login`)
    - View and search the catalogue (`GET /books?search=...`)
    - Borrow available books (`POST /books/borrow`) and return borrowed books (`POST /books/return`)
    - View their active loans and complete loan history (`GET /books/my-borrowed`, `GET /users/me/history`)
    - See overdue reminder messages immediately upon logging in and mark them as read (`GET /reminders/my`, `POST /reminders/{id}/read`)
- **Pre-Seeded 500-Book Catalogue**
  - On startup, `DatabaseInitializer.MigrateDatabaseAsync()` applies EF Core migrations and seeds **500 curated Computer Science and Mathematics books** (250 CS + 250 Math classics) if the `books` table is empty, while leaving `users` empty for the initial librarian sign-up flow.
- **Production Hardening**
  - Concurrency-safe borrowing using PostgreSQL transactions, `SELECT * FROM books ... FOR UPDATE` row-level locking, and the partial unique index `idx_one_active_borrow_per_book` (`WHERE returned_at IS NULL`).
  - Soft deletes (`deleted_at`) on `books` and `users` so borrowing history is preserved, paired with partial unique index `idx_unique_active_user_email` (`WHERE deleted_at IS NULL`) so soft-deleted users' emails can be reused.
  - Strict separation between EF Core entities (`Data/Entities`) and public API contracts (`Contracts`).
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
        └── LibraryReference.Api.Tests/        # xUnit unit tests with mocked ILibraryRepository
```

---

## Old Patterns vs. SharpAndRusty Patterns

This reference application deliberately replaces common imperative/exception-driven .NET idioms with explicit, composable patterns from the **Esox.SharpAndRusty** ecosystem.

### 1. Expected Failures: Exceptions vs. `Result<T, Error>`

**Traditional pattern (exceptions as control flow):**
```csharp
public async Task<BookResponse> GetBookByIdAsync(int id, CancellationToken ct)
{
    if (id <= 0)
        throw new ArgumentException("Book ID must be positive");

    var book = await _repo.FindBookByIdAsync(id, ct);
    if (book == null)
        throw new KeyNotFoundException("Book not found");

    return BookResponse.FromEntity(book);
}
```
Callers have no compile-time signal about what can fail, and every expected `404` or `409` incurs exception allocation and stack-unwinding overhead.

**SharpAndRusty pattern (`Result<T, Error>` + railway composition):**
```csharp
public async Task<Result<BookResponse, Error>> GetBookByIdAsync(int id, CancellationToken ct = default)
{
    return await RequestValidators.ValidatePositiveId(id, "book id")
        .BindAsync(validId => repository.FindBookByIdAsync(validId, ct))
        .BindAsync(option => option.ToResult(() => Error.New("Book not found", ErrorKind.NotFound)))
        .MapAsync(BookResponse.FromEntity);
}
```
`ToResult` creates the not-found error only when the option is empty. Validation and repository errors flow through unchanged, while successful values are mapped to responses. The cancellation token is passed to the repository; the composition steps do not independently check it. Failure is explicit in the return type, categorized with `ErrorKind`, and zero exceptions are thrown for normal domain outcomes.

---

### 2. Missing Values & EF Core Queries: `null` vs. `Option<T>` & `ExecuteSafeAsync`

**Traditional pattern (nullable references + manual `try`/`catch`):**
```csharp
public async Task<Book?> FindBookByIdAsync(int id, CancellationToken ct)
{
    try
    {
        return await _dbContext.Books
            .AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == id && b.DeletedAt == null, ct);
    }
    catch (DbException ex)
    {
        // Easy to forget, inconsistent mapping across repositories
        throw;
    }
}
```

**SharpAndRusty pattern (`Esox.SharpAndRusty.EntityFrameworkCore`):**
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

**Traditional pattern (stops at the first error):**
```csharp
if (string.IsNullOrWhiteSpace(request.FullName))
    return BadRequest(new { error = "full name is required" });
if (!request.Email.Contains('@'))
    return BadRequest(new { error = "email must be valid" });
if (request.Password.Length < 6)
    return BadRequest(new { error = "password too short" });
```
A user with three invalid fields has to submit the form three times to discover all of them.

**SharpAndRusty pattern (`Validation<T, Error>` + `Apply`):**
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

**Traditional pattern:**
```csharp
[HttpGet]
public async Task<IActionResult> ListBooks([FromQuery] string? search, CancellationToken ct)
```

**SharpAndRusty pattern (`Esox.SharpAndRusty.AspNetCore`):**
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

**Traditional pattern:**
```csharp
[HttpDelete("{id:int}")]
public async Task<IActionResult> DeleteBook(int id, CancellationToken ct)
{
    try
    {
        await _bookService.DeleteBookAsync(id, ct);
        return NoContent();
    }
    catch (ArgumentException ex) { return BadRequest(ex.Message); }
    catch (KeyNotFoundException ex) { return NotFound(ex.Message); }
    catch (InvalidOperationException ex) { return Conflict(ex.Message); }
    catch (Exception) { return StatusCode(500, "Internal server error"); }
}
```

**SharpAndRusty pattern:**
```csharp
[HttpDelete("{id:int}")]
[Authorize(Roles = "Librarian")]
public async Task<IActionResult> DeleteBook(int id, CancellationToken ct)
{
    var result = await bookService.DeleteBookAsync(id, ct);
    return result.ToNoContentResult();
}
```
`ErrorKind` maps consistently to RFC 7807 `ProblemDetails` across every endpoint (`InvalidInput` -> `400`, `PermissionDenied` -> `403`, `NotFound` -> `404`, `AlreadyExists` -> `409`, `Io` -> `500`), while `UseResultMiddlewareDevelopment()` / `UseResultMiddlewareProduction()` handles any truly unexpected exceptions globally.

---

### 6. Compile-Time Discipline: Silent Ignored Errors vs. Roslyn Analyzers

With `Esox.SharpAndRusty.Analyzers` configured in `.editorconfig`:
```ini
dotnet_diagnostic.ESOX1001.severity = error   # Result<T, E> must be used
dotnet_diagnostic.ESOX1002.severity = error   # Option<T> must be used
dotnet_diagnostic.ESOX1003.severity = error   # Result<T, E> must not be default-initialized
dotnet_diagnostic.ESOX1004.severity = warning # Prefer Match over throwing Unwrap/Expect
```
Forgetting to inspect a `Result` or `Option` (even after `await`) fails the build immediately — bringing Rust's `#[must_use]` guarantee to C#.

---

## Summary of Advantages

| Advantage | Why It Matters in Practice |
|---|---|
| **Honest Method Signatures** | Looking at `Task<Result<BookResponse, Error>>` immediately tells you the operation can fail and why — no hidden exception contracts. |
| **Zero Exception Overhead for Expected Paths** | Missing records (`404`), conflicts (`409`), and validation errors (`400`) flow as lightweight `readonly struct` values instead of throwing exceptions. |
| **All-at-Once Validation** | `Validation<T, E>` collects every field error in a single round-trip, improving both API ergonomics and frontend UX. |
| **Uniform RFC 7807 Error Responses** | Every endpoint returns consistent `ProblemDetails` / `ValidationProblemDetails` without hand-written error wrappers. |
| **Compile-Time Safety (`ESOX1001`–`ESOX1004`)** | Ignored results and default-initialized structs are caught at build time rather than in production. |
| **Effortless Unit Testing** | Mocking `ILibraryRepository` to return `Result.Ok(...)`, `Result.Err(...)`, `Option.Some(...)`, or `Option.None()` exercises every HTTP status code cleanly without a live database. |

---

## Running the Application

Prerequisites: **.NET 10 SDK**, **Docker Desktop** (for PostgreSQL), and **Node.js 22+**.

```bash
dotnet run --project Reference/src/LibraryReference.AppHost
```

Aspire starts PostgreSQL, pgAdmin, `LibraryReference.Api` (applying migrations and seeding the 500 CS & Math books), and the React + TypeScript frontend. On first start, open the web app from the Aspire Dashboard to create the initial Librarian account.

Earlier versions may have an outdated schema in the persistent development volume despite EF reporting the initial migration as applied. See [Database migration baseline](Reference/README.md#database-migration-baseline) for the manual recovery procedure and the policy for future migrations. **Recreating the volume destroys its existing data**; back up anything needed first.

## Running Tests

Run unit tests without Docker:

```bash
dotnet test Reference/LibraryReference.slnx --filter "Category!=Integration"
```

Run the complete suite (requires Docker for the PostgreSQL Testcontainers integration tests):

```bash
dotnet test Reference/LibraryReference.slnx
```

Integration tests use the xUnit trait `Category=Integration`. Container startup and database migration errors fail the tests.
