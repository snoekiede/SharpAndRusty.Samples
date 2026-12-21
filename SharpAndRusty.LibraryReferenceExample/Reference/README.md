# SharpAndRusty Library Reference Application (.NET + Aspire)

An educational .NET 10 library application using Aspire, PostgreSQL, EF Core, Swagger, and React. It explores concepts from *Building Production Web APIs with Go* rather than claiming exact feature parity or production readiness. See the [request walkthrough](WALKTHROUGH.md) for a detailed borrowing trace.

## Architecture

```mermaid
flowchart LR
    Browser[React and TypeScript browser] -->|HTTP and JWT| API[ASP.NET Core API]
    API --> Services[Application services]
    Services --> Repo[EF Core repository]
    Repo --> DB[(PostgreSQL)]
    Admin[pgAdmin] --> DB
    Host[Aspire AppHost] -. orchestrates .-> API
    Host -. orchestrates .-> DB
    Host -. orchestrates .-> Admin
    Host -. starts Vite .-> Browser
```

The AppHost starts a Vite development server; the browser communicates directly with the API. ServiceDefaults configures telemetry, service discovery, resilience for configured HTTP clients, and health endpoints. These defaults are not a substitute for deployment-specific security and operational configuration.

| Go Book Concept | .NET + Aspire + SharpAndRusty Equivalent |
|---|---|
| `pgx` + `sqlc` (`db.Querier`) | EF Core + `ILibraryRepository` + `Esox.SharpAndRusty.EntityFrameworkCore` (`SingleOrNoneAsync`, `ExecuteSafeAsync`, `SaveChangesSafeAsync`) |
| `Goose` database migrations | EF Core migrations applied on startup via `DatabaseInitializer.MigrateDatabaseAsync()` |
| `SELECT ... FOR UPDATE` + partial unique index | PostgreSQL transaction with `SELECT *, xmin FROM books ... FOR UPDATE` and `idx_one_active_borrow_per_book` in `LibraryDbContext` |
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
- `tests/LibraryReference.Api.Tests` — xUnit unit and PostgreSQL Testcontainers integration tests

## SharpAndRusty packages

The API project references these versions directly; the project file is authoritative when updating dependencies:

| Package | Version | Role in this sample |
| --- | --- | --- |
| `Esox.SharpAndRusty` | 2.0.1 | `Result`, `Option`, `Validation`, error types, and composition extensions. |
| `Esox.SharpAndRusty.EntityFrameworkCore` | 2.0.0 | EF Core option-returning queries and safe database execution/save helpers. |
| `Esox.SharpAndRusty.AspNetCore` | 2.0.0 | Option model binding, result-to-HTTP conversion, and result middleware. |
| `Esox.SharpAndRusty.Analyzers` | 2.0.0 | Compile-time diagnostics for supported result/option usage patterns. `ESOX1001`–`ESOX1003` are errors and `ESOX1004` is a warning in `.editorconfig`. |

See the [source-based composition examples](../README.md#old-patterns-vs-sharpandrusty-patterns). Explicit results model expected failures; database exceptions and unexpected failures still need handling.

## Passwords and JWT configuration

`AuthService` uses ASP.NET Core Identity's `PasswordHasher<User>` directly, without the full Identity user-management stack. It stores a salted one-way hash in `password_hash`, not an encrypted password. Login verifies the supplied password; `SuccessRehashNeeded` triggers an opportunistic replacement hash. A failed hash update is logged and does not block a valid login. Unknown users take a dummy hashing path; this is not a guarantee of identical response times.

The API requires `Jwt:SigningKey` of at least 32 characters and uses its UTF-8 bytes for HS256 signing. Use a high-entropy random key, not a memorable password. `Jwt:Issuer` and `Jwt:Audience` default to `LibraryReference.Api` and `LibraryReference.Web`; configured values must be nonempty and are used for both issuance and validation. Tokens expire after 12 hours. The signing key has no built-in default; see the [first-run instructions](#running-with-net-aspire) for supplying it without committing it.

The sample frontend stores its token in browser `localStorage`, and the API's frontend CORS policy allows any origin. The local HTTP launch profile does not provide transport encryption. Assess token storage, CORS, HTTPS, key management, and other deployment requirements before adapting this sample for a real deployment.

## Revoking access for deactivated users

JWTs are stateless and live for 12 hours, so the API revalidates the account on every authenticated request. `JwtAccountValidator` runs from the JwtBearer `OnTokenValidated` event and rejects the token (HTTP 401) when the user no longer exists, has been deactivated, or has a different role than the one in the token. If the database lookup fails, the request is rejected (fail closed).

Trade-offs: this costs one indexed primary-key lookup per request, and a change takes effect immediately. Alternatives are a security stamp / token version claim, or short-lived access tokens with refresh-token revocation. A short-lived cache in front of the lookup would reduce load at the cost of a small revocation delay.

## Deleting readers and orphaned loans

A reader with outstanding loans cannot be deleted: `DELETE /users/{id}` returns `409 Conflict` until every borrowed book has been returned. Returns are not blocked by the loan owner's account state, so a librarian can record a return for a deactivated reader. The acting account must still be authenticated and active.

In the web UI, librarians can open a reader's **Loan History**, including for a deactivated reader, and select **Record Return** for an outstanding loan. Confirm the book and reader in the dialog. If the return conflicts, the dialog closes and the UI automatically refreshes the history, catalogue and overdue views. If a refresh fails, the UI reports the failure.

The delete check and the borrow operation are serialised with row locks. Locks are always taken in the order book, then user: borrow locks the book `FOR UPDATE` and the user `FOR SHARE`, delete locks the user `FOR UPDATE` before counting active loans, and returns lock the book `FOR UPDATE`. A new loan therefore cannot slip in while a delete is in progress, and a borrow that starts after the delete commits no longer finds the user.

## Return workflow

**Breaking API change:** the legacy `POST /books/return` and `POST /books/{bookId}/return-for/{userId}` endpoints have been removed. Consumers must migrate to the new endpoint using the specific loan ID; book and reader IDs cannot substitute for it.

Send `POST /loans/{loanId}/return` with a bearer token and **no request body**. Use the ID of the specific loan from the reader's active loans or loan history, not a book or reader ID. An authenticated reader may return only their own loan; a librarian may return a loan on the reader's behalf. The authenticated principal supplies both the actor ID and role, never the request. An invalid loan ID yields `400 Bad Request`; a missing loan or another reader's loan yields `404 Not Found`; an already returned loan or a changed book association yields `409 Conflict`. Authentication and authorization can reject a request before these checks.

The return records the actor in `borrowed_books.returned_by_user_id` (the reader for a self-return, the librarian otherwise); assisted returns are also logged with an `AUDIT:` prefix. The [return walkthrough](WALKTHROUGH.md#returning-a-loan) shows the locking sequence and why a stale request cannot return a newer loan of the same book.

## Initial librarian setup and the bootstrap secret

`GET /auth/status` checks for a non-deleted librarian; `POST /auth/setup` creates the first one and returns a token. Reader registration requires a librarian to exist. Outside Development, the API requires `Setup:BootstrapSecret` at startup. When a secret is configured in any environment, setup must supply it in `X-Setup-Secret`; an invalid or missing value returns 401. Development permits an unconfigured API secret, but the AppHost declares its own required secret parameter. The web setup form sends the provided value.

Setup acquires a transaction-scoped PostgreSQL advisory lock and rechecks for an existing librarian inside the transaction. Concurrent setup requests therefore cannot both create the initial librarian. Store the bootstrap secret separately from the signing key and never commit either.

## Concurrency strategy

PostgreSQL's default isolation level is Read Committed, so a transaction alone does not make a check-then-update sequence safe. Where multiple locks are needed, `EfLibraryRepository` uses the order **librarian-set advisory lock → book row → user row → loan row**; operations acquire only the locks they need. The transaction-scoped advisory lock serializes setup and changes that could remove an active librarian. It is automatically released with the transaction.

| Operation | Protection |
| --- | --- |
| `CreateInitialLibrarianAsync` | Advisory lock, then re-check that no librarian exists |
| `SetUserActiveStatusAsync` (deactivate) | Advisory lock, then user `FOR UPDATE`, so two librarians cannot deactivate each other |
| `SoftDeleteUserAsync` | Advisory lock, then user `FOR UPDATE`; the last active librarian cannot be removed |
| `BorrowBookAsync` | Book `FOR UPDATE`, then user `FOR SHARE` |
| Return workflow | Discover the book without a lock, lock the book `FOR UPDATE`, then re-read the exact loan `FOR UPDATE` and validate its association, ownership and status inside the transaction |
| `UpdateBookAsync` | Optimistic concurrency on PostgreSQL's `xmin`, exposed as `version` on the book |

Competing returns serialize on the book lock. After the lock is acquired, the workflow rechecks the specified loan instead of selecting the book's current active loan, so a delayed request cannot affect a newer loan.

For edits, `Book.Version` is mapped with `IsRowVersion()` to PostgreSQL's system `xmin` concurrency token. When supplied, a stale client `version` results in a 409 and no update. If omitted, EF still uses the version read by the repository to detect a change between its read and save; it does not detect that the client's earlier copy was stale. `UpdateBookAsync` does not explicitly issue `SELECT FOR UPDATE`.

Raw `FromSql` queries on `books` must select `xmin` explicitly (`SELECT *, xmin ...`) because `SELECT *` does not return PostgreSQL system columns.

A loan's `BorrowedAt`, its book's `UpdatedAt`, and its due date use one clock reading after the borrow locks and checks succeed. The due date is that instant plus the requested loan duration (14 days by default), rather than a separate clock reading before waiting for locks.

### Why `Book.Available` exists

Availability is also derivable from the loan table (`!book.BorrowRecords.Any(l => l.ReturnedAt == null)`). `Book.Available` is deliberately denormalised so catalogue reads can use the book row without joining loans. Borrow and return update it while holding the book lock; creation initializes it to true. The partial unique index `idx_one_active_borrow_per_book` enforces at most one unreturned loan independently of the flag. `idx_unique_active_user_email` similarly enforces unique email values for non-deleted users; deactivation alone does not free an email. Both application transactions and database constraints matter: direct writes that bypass the repository can leave the flag inconsistent.

## Running with .NET Aspire

Prerequisites: Git, the .NET 10 SDK, Node.js 22.12 or later in the Node 22 release line, npm, and a running Docker daemon. Container images and package restores require network access. The commands below use Bash; start in the directory where you want the clone:

```bash
git clone https://github.com/snoekiede/SharpAndRusty.Samples.git
cd SharpAndRusty.Samples/SharpAndRusty.LibraryReferenceExample/Reference
dotnet restore LibraryReference.slnx
(cd src/LibraryReference.Web && npm ci)
```

Generate two independent, high-entropy secrets using a trusted secret manager: a signing key of at least 32 characters and a bootstrap secret. Do not commit them, paste them into tracked configuration files, or reuse example values. The AppHost defines two secret parameters and passes them to the API as `Jwt__SigningKey` and `Setup__BootstrapSecret`. The AppHost project does **not** declare a user-secrets ID, so `dotnet user-secrets set --project src/LibraryReference.AppHost` is not configured in a fresh clone. Either supply the values via Aspire's dashboard prompts or use process environment variables. For example, in Bash (input is hidden):

```bash
read -rs -p 'JWT signing key: ' jwt_key; echo
read -rs -p 'Bootstrap secret: ' bootstrap_secret; echo
env "Parameters__jwt-signing-key=$jwt_key" "Parameters__setup-bootstrap-secret=$bootstrap_secret" dotnet run --project src/LibraryReference.AppHost --launch-profile http
unset jwt_key bootstrap_secret
```

On Windows PowerShell, from the same `Reference` directory, use the following instead (the environment values exist in the current process until removed):

```powershell
${env:Parameters__jwt-signing-key} = [System.Net.NetworkCredential]::new('', (Read-Host 'JWT signing key' -AsSecureString)).Password
${env:Parameters__setup-bootstrap-secret} = [System.Net.NetworkCredential]::new('', (Read-Host 'Bootstrap secret' -AsSecureString)).Password
try { dotnet run --project src/LibraryReference.AppHost --launch-profile http }
finally { Remove-Item Env:Parameters__jwt-signing-key, Env:Parameters__setup-bootstrap-secret }
```

Environment variables can be visible to local processes or diagnostics; use the dashboard or an appropriate secret store when that exposure is unsuitable. The `http` launch profile is for local development. Open the Aspire dashboard URL printed by the AppHost, then open the web endpoint listed for `web`. Complete the initial librarian form using the same bootstrap secret. Afterwards, sign in, register a reader, and use the catalogue. The API's `/swagger` endpoint is available from the `api` resource link.

For the API started independently, configure its `ConnectionStrings:librarydb` PostgreSQL connection string as well as `Jwt:SigningKey` (and `Setup:BootstrapSecret` outside Development). Unlike the AppHost, the API project has a user-secrets ID. Use `dotnet user-secrets set --project src/LibraryReference.Api` with the appropriate configuration key, or provide `ConnectionStrings__librarydb`, `Jwt__SigningKey`, and `Setup__BootstrapSecret` through a secure environment or secret provider. Do not commit connection strings or credentials. The frontend defaults to `http://localhost:5200` when `VITE_API_BASE_URL` is unset; Aspire supplies the API endpoint automatically.

Aspire starts PostgreSQL with a persistent volume, pgAdmin, the API, and the Vite frontend. The API applies pending migrations at startup. If the books table is empty, it attempts to load the embedded 500-book catalogue; a seed-loading failure is logged and skips seeding.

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

Run repository and migration integration tests against real PostgreSQL, excluding HTTP tests:

```bash
dotnet test LibraryReference.slnx --filter 'Category=Integration&FullyQualifiedName!~FullHttpIntegrationTests&FullyQualifiedName!~HttpFixtureIsolationTests&FullyQualifiedName!~LoanReturnJwtHttpIntegrationTests'
```

Run the full HTTP integration tests or all tests:

```bash
dotnet test LibraryReference.slnx --filter 'FullyQualifiedName~FullHttpIntegrationTests|FullyQualifiedName~HttpFixtureIsolationTests|FullyQualifiedName~LoanReturnJwtHttpIntegrationTests'
dotnet test LibraryReference.slnx
```

Unit tests exercise isolated application behavior and may use mocks. Repository integration tests exercise EF Core migrations, repository operations and PostgreSQL concurrency against a disposable Testcontainers PostgreSQL instance. The full HTTP suite starts the real `Program` with `WebApplicationFactory` and exercises startup migrations and seeding, middleware, JWT authentication and account revalidation, authorization, controllers, services, password hashing and the PostgreSQL repository. It uses test-only secrets and creates a separate database in the container for each test, disposing the host and database afterward. A fixed historical clock is used only to issue the expired-token test's JWT; bearer validation still runs normally.

All integration tests have the xUnit trait `Category=Integration`. Docker must be running; container, application startup and migration failures fail tests rather than silently skipping assertions. These tests use only their disposable container databases, not the Aspire volume. The existing CI integration job runs both repository and full HTTP tests and verifies full HTTP discovery.

The [CI workflow](../../.github/workflows/ci.yml) runs on pushes to `main`, pull requests targeting `main`, and manual dispatch. Independent Ubuntu jobs build and test the backend, run PostgreSQL integration tests, and build and test the frontend. The backend and integration jobs upload test results; the backend also uploads coverage. CI checks for a missing coverage report and fails if no integration tests execute.

## Reproducing CI checks

From the `Reference` directory, with the .NET 10 SDK installed:

```bash
dotnet restore LibraryReference.slnx --force-evaluate -p:NuGetAudit=true -p:NuGetAuditMode=all '-warnaserror:NU1900,NU1901,NU1902,NU1903,NU1904,NU1905'
dotnet package list --project LibraryReference.slnx --vulnerable --include-transitive --no-restore
dotnet build LibraryReference.slnx --configuration Release --no-restore --warnaserror
dotnet test tests/LibraryReference.Api.Tests/LibraryReference.Api.Tests.csproj --configuration Release --no-build --no-restore --filter 'Category!=Integration' --collect 'XPlat Code Coverage' --logger 'trx;LogFileName=unit-tests.trx' --results-directory TestResults/unit
dotnet test tests/LibraryReference.Api.Tests/LibraryReference.Api.Tests.csproj --configuration Release --no-build --no-restore --filter 'Category=Integration' --logger 'trx;LogFileName=integration-tests.trx' --results-directory TestResults/integration
```

The integration command needs Docker. CI additionally checks the integration TRX to ensure integration and full HTTP tests executed, and uploads both TRX reports and unit-test coverage. The Release build treats compiler and analyzer warnings as errors without changing the configured `.editorconfig` severities. NuGet audit checks direct and transitive dependencies: all known vulnerability severities and failures to obtain audit data fail the audited restore.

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
