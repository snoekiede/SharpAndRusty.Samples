using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data.Repositories;

/// <summary>
/// Shared locking, pattern-escaping, and retry-safe execution helpers for PostgreSQL EF Core repositories.
/// </summary>
internal static class RepositoryHelpers
{
    // Transaction-scoped advisory lock guarding every change to the set of active librarians (setup, deactivate,
    // delete). Row locks cannot protect "at least one librarian remains" because the rule spans several rows.
    //
    // Lock acquisition order used across all repositories (always acquire in this order to avoid deadlocks):
    //   1. librarian-set advisory lock   (setup, deactivate, delete user)
    //   2. books row   FOR UPDATE        (borrow, return, delete book)
    //   3. users row   FOR SHARE/UPDATE  (borrow takes SHARE, delete/deactivate user take UPDATE)
    //   4. loan row    FOR UPDATE        (return, after locking its book)
    private const long LibrarianSetLockKey = 0x4C49425F4C4942L;

    internal const string LikeEscapeChar = "\\";

    internal static Task<int> LockLibrarianSetAsync(LibraryDbContext dbContext, CancellationToken ct) =>
        dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({LibrarianSetLockKey})", ct);

    /// <summary>
    /// Escapes PostgreSQL LIKE/ILIKE wildcard characters (<c>\</c>, <c>%</c>, <c>_</c>) so user search
    /// terms match literally rather than acting as SQL wildcards.
    /// </summary>
    internal static string EscapeLikePattern(string term)
    {
        var escaped = term
            .Trim()
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

        return $"%{escaped}%";
    }

    /// <summary>
    /// Runs a transactional operation inside EF Core's execution strategy, clearing tracked entities at the
    /// start of each attempt so transient retries never leak stale state from a prior failed attempt.
    /// </summary>
    internal static Task<T> ExecuteRetryableAsync<T>(
        LibraryDbContext dbContext,
        Func<Task<T>> operation)
    {
        var strategy = dbContext.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();
            return await operation();
        });
    }
}
