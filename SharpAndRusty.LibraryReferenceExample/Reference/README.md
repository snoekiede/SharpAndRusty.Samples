# SharpAndRusty Library Reference Application (.NET + Aspire)

A reference application demonstrating the **Esox.SharpAndRusty** NuGet ecosystem (`Esox.SharpAndRusty`, `Esox.SharpAndRusty.EntityFrameworkCore`, `Esox.SharpAndRusty.AspNetCore`, and `Esox.SharpAndRusty.Analyzers`) in **.NET 10 + .NET Aspire + PostgreSQL**, implementing the same domain, hardening patterns, and API capabilities as *Building Production Web APIs with Go*, plus **Swagger UI** and a **React + TypeScript** frontend.

## Architecture

| Go Book Concept | .NET + Aspire + SharpAndRusty Equivalent |
|---|---|
| `pgx` + `sqlc` (`db.Querier`) | EF Core + `ILibraryRepository` + `Esox.SharpAndRusty.EntityFrameworkCore` (`SingleOrNoneAsync`, `ExecuteSafeAsync`, `SaveChangesSafeAsync`) |
| `Goose` database migrations | EF Core migrations applied on startup via `DatabaseInitializer.MigrateDatabaseAsync()` |
| `SELECT ... FOR UPDATE` + partial unique index `idx_one_active_borrow_per_book` | PostgreSQL transaction + `FromSqlInterpolated("SELECT * FROM books ... FOR UPDATE")` + partial unique index in `LibraryDbContext` |
| Soft deletes (`deleted_at`) + partial unique index `idx_unique_active_user_email` | Soft deletes on `books` and `users` + partial unique index `WHERE deleted_at IS NULL`, mapped to `ErrorKind.AlreadyExists` -> `409 Conflict` |
| Separate DB models & API DTOs | `Data/Entities/*` separate from `Contracts/*` |
| Validation & error responses | `Validation<T, Error>` (accumulates *all* validation errors into RFC 7807 `ValidationProblemDetails`) + `Result<T, Error>` railway pipelines + `Esox.SharpAndRusty.AspNetCore` |
| Compile-time safety | `Esox.SharpAndRusty.Analyzers` (`ESOX1001`–`ESOX1003` promoted to errors in `.editorconfig`, `ESOX1004` as warning) |
| Swaggo Swagger UI | `Swashbuckle.AspNetCore` at `/swagger` with XML documentation comments |
| `/health/live` & `/health/ready` | Aspire `ServiceDefaults` + `/health/live` and `/health/ready` |
| Docker Compose | `.NET Aspire AppHost` (PostgreSQL + pgAdmin + API + React/Vite frontend) |

## Projects

- `src/LibraryReference.AppHost` — .NET Aspire orchestrator (PostgreSQL, pgAdmin, API, React/Vite frontend)
- `src/LibraryReference.ServiceDefaults` — OpenTelemetry, resilience, service discovery, and health checks
- `src/LibraryReference.Api` — ASP.NET Core Web API with EF Core migrations, Swagger, and the `Esox.SharpAndRusty` ecosystem
- `src/LibraryReference.Web` — React + TypeScript + Vite frontend
- `tests/LibraryReference.Api.Tests` — xUnit unit tests with mocked `ILibraryRepository`, plus concurrency integration tests against a real PostgreSQL container (Testcontainers)

## Configuring the JWT signing key

There is no built-in default signing key: the API refuses to start unless `Jwt:SigningKey` (at least 32 characters) is configured. `Jwt:Issuer` and `Jwt:Audience` are optional.

```bash
# Aspire (AppHost passes the secret parameter to the API as Jwt__SigningKey)
dotnet user-secrets set "Parameters:jwt-signing-key" "<random 32+ char value>" --project src/LibraryReference.AppHost

# Running the API on its own
dotnet user-secrets set "Jwt:SigningKey" "<random 32+ char value>" --project src/LibraryReference.Api
```

In production, supply `Jwt__SigningKey` from your secret store (for example Azure Key Vault or an Aspire secret parameter).

## Revoking access for deactivated users

JWTs are stateless and live for 12 hours, so the API revalidates the account on every authenticated request. `JwtAccountValidator` runs from the JwtBearer `OnTokenValidated` event and rejects the token (HTTP 401) when the user no longer exists, has been deactivated, or has a different role than the one in the token. If the database lookup fails, the request is rejected (fail closed).

Trade-offs: this costs one indexed primary-key lookup per request, and a change takes effect immediately. Alternatives are a security stamp / token version claim, or short-lived access tokens with refresh-token revocation. A short-lived cache in front of the lookup would reduce load at the cost of a small revocation delay.

## Deleting readers and orphaned loans

A reader with outstanding loans cannot be deleted: `DELETE /users/{id}` returns `409 Conflict` until every borrowed book has been returned. Returns are never blocked by the reader's account state, and a librarian can record one on the reader's behalf with `POST /books/{bookId}/return-for/{userId}` (Librarian role). The loan stores who recorded the return in `borrowed_books.returned_by_user_id` (the reader for a self-return, the librarian otherwise), and the librarian action is also written to the log with an `AUDIT:` prefix.

In the web UI, librarians can open a reader's **Loan History**, including for a deactivated reader, and select **Record Return** for an outstanding loan. Confirm the book and reader in the dialog. If another user has already recorded the return, close the dialog and use **Refresh History** to reload the loan state.

The delete check and the borrow operation are serialised with row locks. Locks are always taken in the order book, then user: borrow locks the book `FOR UPDATE` and the user `FOR SHARE`, delete locks the user `FOR UPDATE` before counting active loans, and returns lock the book `FOR UPDATE`. A new loan therefore cannot slip in while a delete is in progress, and a borrow that starts after the delete commits no longer finds the user.

## Initial librarian setup and the bootstrap secret

`POST /auth/setup` is anonymous, so outside the Development environment it requires the `X-Setup-Secret` header to match `Setup:BootstrapSecret`. The API refuses to start without that secret when not in Development. An invalid or missing secret returns `401`. The web UI shows a *Setup secret* field on the setup form.

```bash
# Aspire (AppHost passes the secret parameter to the API as Setup__BootstrapSecret)
dotnet user-secrets set "Parameters:setup-bootstrap-secret" "<random value>" --project src/LibraryReference.AppHost
```

The one-time guarantee is database-backed: setup takes a PostgreSQL transaction-scoped advisory lock and re-checks for an existing librarian inside that lock, so two simultaneous requests cannot both succeed.

## Concurrency strategy

PostgreSQL's default isolation level is Read Committed, so a transaction alone does not make a check-then-update sequence safe. Every such operation in `EfLibraryRepository` takes explicit locks, always in the same order: **librarian-set advisory lock → book row → user row**.

| Operation | Protection |
| --- | --- |
| `CreateInitialLibrarianAsync` | Advisory lock, then re-check that no librarian exists |
| `SetUserActiveStatusAsync` (deactivate) | Advisory lock, then user `FOR UPDATE`, so two librarians cannot deactivate each other |
| `SoftDeleteUserAsync` | Advisory lock, then user `FOR UPDATE`; the last active librarian cannot be removed |
| `BorrowBookAsync` / `ReturnBookAsync` / `ReturnBookOnBehalfAsync` | Book `FOR UPDATE` (borrow also user `FOR SHARE`), so a loan is returned exactly once |
| `UpdateBookAsync` | Optimistic concurrency on PostgreSQL's `xmin`, exposed as `version` on the book |

Book edits: clients send back the `version` they loaded. A stale version returns `409 Conflict` and nothing is overwritten. Omitting `version` skips the check (last write wins), and the book row is locked either way.

Raw `FromSql` queries on `books` must select `xmin` explicitly (`SELECT *, xmin ...`) because `SELECT *` does not return PostgreSQL system columns.

A loan's `BorrowedAt`, its book's `UpdatedAt`, and its due date use one clock reading after the borrow locks and checks succeed. The due date is that instant plus the requested loan duration (14 days by default), rather than a separate clock reading before waiting for locks.

### Why `Book.Available` exists

Availability is also derivable from the loan table (`!book.BorrowedBooks.Any(l => l.ReturnedAt == null)`), and the partial unique index `idx_one_active_borrow_per_book` is the real guarantee that a book has at most one active loan. `Book.Available` is a deliberately denormalised flag kept so listing and filtering books needs no join. It is only written while the book row is locked, and integration tests verify that it stays consistent with the loan records through borrow, return and reader deletion.

## Running with .NET Aspire

Prerequisites: **.NET 10 SDK**, **Docker Desktop** (for PostgreSQL), and **Node.js 22+**.

```bash
dotnet run --project src/LibraryReference.AppHost
```

Aspire will:
1. Start a PostgreSQL container (with persistent volume) and pgAdmin
2. Start `LibraryReference.Api`, which applies EF Core migrations and exposes Swagger UI (with JWT Bearer Authorize) at `/swagger`
3. Start the React + TypeScript frontend (`LibraryReference.Web`) wired to the API — on first start with an empty database, the **Initial Librarian Setup** form appears automatically.

## Database migration baseline

The early `20261219000000_InitialLibrarySchema` was revised before release. EF records migration IDs, not their contents, so an older development database can report this migration as applied while still having an incompatible schema. Startup applies pending migrations and seeds the catalogue only when the books table is empty; it does not repair an already-applied older baseline.

To recreate an **earlier disposable development database**, first stop Aspire and any container using the volume. **Removing the volume permanently destroys all data in that volume**, including users, loans and books. Back up anything needed and verify the volume is not shared with another application before proceeding. Inspect the exact volume and its consumers:

```bash
docker volume inspect library-postgres-data
docker ps -a --filter volume=library-postgres-data
```

Only after confirming it is safe to remove, remove each identified stopped container that uses the volume, then explicitly remove the volume (replace the placeholder with the verified container ID):

```bash
docker rm <verified-stopped-container-id>
docker volume rm library-postgres-data
```

Restart Aspire; it will create a fresh volume, apply the baseline and seed the catalogue. If a custom database or volume is used, do not remove `library-postgres-data` blindly; identify and back up that database and follow its own reset procedure. No database or volume is deleted automatically.

This corrected baseline is the starting point for the sample. **Treat migrations as immutable once released**: make subsequent schema changes in new incremental EF Core migrations, and commit their designer files and updated model snapshot with them.

## Running Tests

From the `Reference` directory, run unit tests without Docker:

```bash
dotnet test LibraryReference.slnx --filter "Category!=Integration"
```

Run the complete suite, including PostgreSQL integration tests:

```bash
dotnet test LibraryReference.slnx
```

Integration tests have the xUnit trait `Category=Integration` and use Testcontainers with PostgreSQL. Docker must be running; container startup and migration failures fail the tests rather than silently skipping assertions.

## Reproducing CI checks

From the `Reference` directory, with the .NET 10 SDK installed:

```bash
dotnet restore LibraryReference.slnx --force-evaluate -p:NuGetAudit=true -p:NuGetAuditMode=all '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905'
dotnet package list --project LibraryReference.slnx --vulnerable --include-transitive --no-restore
dotnet build LibraryReference.slnx --configuration Release --no-restore
dotnet test tests/LibraryReference.Api.Tests/LibraryReference.Api.Tests.csproj --configuration Release --no-build --no-restore --filter 'Category!=Integration' --collect 'XPlat Code Coverage' --logger 'trx;LogFileName=unit-tests.trx' --results-directory TestResults/unit
dotnet test tests/LibraryReference.Api.Tests/LibraryReference.Api.Tests.csproj --configuration Release --no-build --no-restore --filter 'Category=Integration' --logger 'trx;LogFileName=integration-tests.trx' --results-directory TestResults/integration
```

The integration command needs Docker. CI additionally checks the integration TRX to ensure at least one test executed, and uploads both TRX reports and unit-test coverage. The Release build respects the analyzer severities in `.editorconfig`. NuGet audit checks direct and transitive dependencies: all known vulnerability severities and failures to obtain audit data fail the audited restore.

With Node.js 22.12 or later in the Node 22 release line installed, run the frontend checks from `src/LibraryReference.Web`:

```bash
npm ci
npx tsc -b
npm run build
npm run lint --if-present
npm test
npm audit --audit-level=high
```

CI runs the frontend tests and runs lint if configured; no lint script is currently defined. The npm audit fails on high or critical findings, or if the audit cannot complete. These checks require access to the configured NuGet and npm registries.
