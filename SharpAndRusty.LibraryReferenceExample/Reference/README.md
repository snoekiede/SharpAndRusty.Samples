# SharpAndRusty Library Reference Application (.NET + Aspire)

A reference application demonstrating the **Esox.SharpAndRusty** NuGet ecosystem (`Esox.SharpAndRusty`, `Esox.SharpAndRusty.EntityFrameworkCore`, `Esox.SharpAndRusty.AspNetCore`, and `Esox.SharpAndRusty.Analyzers`) in **.NET 10 + .NET Aspire + PostgreSQL**, implementing the same domain, hardening patterns, and API capabilities as *Building Production Web APIs with Go*, plus **Swagger UI** and a **React + TypeScript** frontend.

## Architecture

| Go Book Concept | .NET + Aspire + SharpAndRusty Equivalent |
|---|---|
| `pgx` + `sqlc` (`db.Querier`) | EF Core + `ILibraryRepository` + `Esox.SharpAndRusty.EntityFrameworkCore` (`SingleOrNoneAsync`, `ExecuteSafeAsync`, `SaveChangesSafeAsync`) |
| `Goose` database migrations | EF Core migrations applied on startup via `DatabaseInitializer.MigrateAndSeedDatabaseAsync()` |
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
- `tests/LibraryReference.Api.Tests` — xUnit unit tests with mocked `ILibraryRepository`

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

The delete check and the borrow operation are serialised with row locks. Locks are always taken in the order book, then user: borrow locks the book `FOR UPDATE` and the user `FOR SHARE`, delete locks the user `FOR UPDATE` before counting active loans, and returns lock the book `FOR UPDATE`. A new loan therefore cannot slip in while a delete is in progress, and a borrow that starts after the delete commits no longer finds the user.

## Running with .NET Aspire

Prerequisites: **.NET 10 SDK**, **Docker Desktop** (for PostgreSQL), and **Node.js 22+**.

```bash
dotnet run --project src/LibraryReference.AppHost
```

Aspire will:
1. Start a PostgreSQL container (with persistent volume) and pgAdmin
2. Start `LibraryReference.Api`, which applies EF Core migrations and exposes Swagger UI (with JWT Bearer Authorize) at `/swagger`
3. Start the React + TypeScript frontend (`LibraryReference.Web`) wired to the API — on first start with an empty database, the **Initial Librarian Setup** form appears automatically.

## Running Tests

```bash
dotnet test LibraryReference.slnx
```
