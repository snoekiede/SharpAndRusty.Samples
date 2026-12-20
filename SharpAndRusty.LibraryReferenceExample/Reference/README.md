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
