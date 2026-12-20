using Esox.SharpAndRusty.EntityFrameworkCore.Types;
using Esox.SharpAndRusty.Types;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LibraryReference.Api.Data;

/// <summary>
/// Translates <see cref="DbError"/> from <c>Esox.SharpAndRusty.EntityFrameworkCore</c>
/// into domain <see cref="Error"/> values with accurate <see cref="ErrorKind"/> for HTTP mapping.
/// </summary>
public static class DbErrorMapper
{
    private const string PostgresUniqueViolationSqlState = "23505";

    public static Error ToDomainError(DbError dbError, string operationContext)
    {
        if (dbError.Kind == DbErrorKind.ConcurrencyConflict || dbError.Exception is DbUpdateConcurrencyException)
        {
            return Error.New("The record was modified by someone else. Reload it and try again.", ErrorKind.AlreadyExists)
                .WithMetadata("reason", "concurrency-conflict");
        }

        if (TryExtractPostgresException(dbError.Exception, out var pgEx) &&
            pgEx.SqlState == PostgresUniqueViolationSqlState)
        {
            if (string.Equals(pgEx.ConstraintName, LibraryDbContext.UniqueActiveUserEmailIndex, StringComparison.OrdinalIgnoreCase))
            {
                return Error.New("Email already exists", ErrorKind.AlreadyExists)
                    .WithMetadata("constraint", pgEx.ConstraintName ?? LibraryDbContext.UniqueActiveUserEmailIndex);
            }

            if (string.Equals(pgEx.ConstraintName, LibraryDbContext.OneActiveBorrowPerBookIndex, StringComparison.OrdinalIgnoreCase))
            {
                return Error.New("Book is not available for borrowing", ErrorKind.AlreadyExists)
                    .WithMetadata("constraint", pgEx.ConstraintName ?? LibraryDbContext.OneActiveBorrowPerBookIndex);
            }
        }

        if (dbError.Kind == DbErrorKind.ConstraintViolation)
        {
            if (string.Equals(dbError.ConstraintName, LibraryDbContext.UniqueActiveUserEmailIndex, StringComparison.OrdinalIgnoreCase))
            {
                return Error.New("Email already exists", ErrorKind.AlreadyExists);
            }

            if (string.Equals(dbError.ConstraintName, LibraryDbContext.OneActiveBorrowPerBookIndex, StringComparison.OrdinalIgnoreCase))
            {
                return Error.New("Book is not available for borrowing", ErrorKind.AlreadyExists);
            }
        }

        return dbError.ToError().WithContext(operationContext);
    }

    private static bool TryExtractPostgresException(Exception? exception, out PostgresException pgException)
    {
        var current = exception;
        while (current is not null)
        {
            if (current is PostgresException pg)
            {
                pgException = pg;
                return true;
            }

            current = current.InnerException;
        }

        pgException = null!;
        return false;
    }
}
