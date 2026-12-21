using LibraryReference.Api.Data;
using LibraryReference.Api.Data.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LibraryReference.Api.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class MigrationIntegrationTests : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        var started = false;
        try
        {
            await _container.StartAsync();
            started = true;
        }
        finally
        {
            if (!started)
            {
                await _container.DisposeAsync();
                _container = null;
            }
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    private LibraryDbContext CreateContext() => new(
        new DbContextOptionsBuilder<LibraryDbContext>().UseNpgsql(_container!.GetConnectionString()).Options);

    [Fact]
    public async Task FreshMigration_MatchesModelAndEnforcesPostgresConstraints()
    {
        await using var context = CreateContext();
        Assert.Empty(await ReadRowsAsync(context, """
            SELECT tablename FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename
            """));
        Assert.False(context.Database.HasPendingModelChanges());
        var migrationIds = context.Database.GetMigrations().ToArray();
        Assert.Contains("20261219000000_InitialLibrarySchema", migrationIds);
        Assert.Equal(migrationIds, await context.Database.GetPendingMigrationsAsync());
        var migrations = context.GetService<IMigrationsAssembly>();
        var migration = migrations.CreateMigration(migrations.Migrations[migrationIds[^1]], context.Database.ProviderName!);
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var snapshot = initializer.Initialize(migrations.ModelSnapshot!.Model, designTime: true);
        var target = initializer.Initialize(migration.TargetModel, designTime: true);
        Assert.False(context.GetService<IMigrationsModelDiffer>().HasDifferences(snapshot.GetRelationalModel(), target.GetRelationalModel()));

        await context.Database.MigrateAsync();

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal(migrationIds, await context.Database.GetAppliedMigrationsAsync());
        var expectedTables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName()!)
            .Append("__EFMigrationsHistory").Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var actualTables = await ReadRowsAsync(context, "SELECT tablename FROM pg_tables WHERE schemaname = 'public'");
        Assert.Equal(expectedTables, actualTables.OrderBy(name => name, StringComparer.Ordinal).ToArray());
        var modelColumns = context.Model.GetEntityTypes().SelectMany(entity =>
        {
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            return entity.GetProperties()
                .Where(property => property.GetColumnName(table) != "xmin")
                .Select(property => $"{entity.GetTableName()}.{property.GetColumnName(table)}|{property.GetColumnType()}|{property.IsNullable}");
        }).OrderBy(value => value).ToArray();
        var databaseColumns = await ReadRowsAsync(context, """
            SELECT c.relname || '.' || a.attname || '|' || format_type(a.atttypid, a.atttypmod) || '|' ||
                   CASE WHEN a.attnotnull THEN 'False' ELSE 'True' END
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname IN ('books', 'users', 'borrowed_books', 'reminders')
              AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY 1
            """);
        Assert.Equal(modelColumns, databaseColumns.OrderBy(value => value).ToArray());
        Assert.Contains("users.password_hash|text|False", databaseColumns);
        Assert.Contains("borrowed_books.returned_by_user_id|integer|True", databaseColumns);

        var version = context.Model.FindEntityType(typeof(Book))!.FindProperty(nameof(Book.Version))!;
        Assert.Equal("xmin", version.GetColumnName());
        Assert.Equal("xid", version.GetColumnType());
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, version.ValueGenerated);
        Assert.Equal(new[] { "xmin|xid|-2" }, await ReadRowsAsync(context, """
            SELECT a.attname || '|' || format_type(a.atttypid, a.atttypmod) || '|' || a.attnum
            FROM pg_attribute a WHERE a.attrelid = 'public.books'::regclass AND a.attname = 'xmin'
            """));

        var modelIndexes = context.Model.GetEntityTypes().SelectMany(entity => entity.GetIndexes())
            .Select(index => index.GetDatabaseName()!).OrderBy(name => name).ToArray();
        var databaseIndexes = await ReadRowsAsync(context, """
            SELECT i.relname FROM pg_index x
            JOIN pg_class i ON i.oid = x.indexrelid
            JOIN pg_class t ON t.oid = x.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND t.relname IN ('books', 'users', 'borrowed_books', 'reminders') AND NOT x.indisprimary
            ORDER BY 1
            """);
        Assert.Equal(modelIndexes, databaseIndexes.OrderBy(name => name).ToArray());
        Assert.Equal(new[] { "idx_books_deleted_at|deleted_at|False", "idx_users_deleted_at|deleted_at|False" }, await ReadRowsAsync(context, """
            SELECT i.relname || '|' || a.attname || '|' || CASE WHEN x.indisunique THEN 'True' ELSE 'False' END
            FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
            JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = x.indkey[0]
            WHERE i.relname IN ('idx_books_deleted_at', 'idx_users_deleted_at') AND x.indpred IS NULL ORDER BY 1
            """));
        Assert.Equal(new[]
        {
            "idx_one_active_borrow_per_book|book_id|True|(returned_at IS NULL)",
            "idx_unique_active_user_email|email|True|(deleted_at IS NULL)"
        }, await ReadRowsAsync(context, """
            SELECT i.relname || '|' || a.attname || '|' || CASE WHEN x.indisunique THEN 'True' ELSE 'False' END || '|' || pg_get_expr(x.indpred, x.indrelid)
            FROM pg_index x JOIN pg_class i ON i.oid = x.indexrelid
            JOIN pg_attribute a ON a.attrelid = x.indrelid AND a.attnum = x.indkey[0]
            WHERE i.relname IN ('idx_one_active_borrow_per_book', 'idx_unique_active_user_email') ORDER BY 1
            """));
        Assert.Equal(new[]
        {
            "FK_borrowed_books_books_book_id|FOREIGN KEY (book_id) REFERENCES books(id) ON DELETE CASCADE",
            "FK_borrowed_books_users_returned_by_user_id|FOREIGN KEY (returned_by_user_id) REFERENCES users(id) ON DELETE RESTRICT",
            "FK_borrowed_books_users_user_id|FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE",
            "FK_reminders_books_book_id|FOREIGN KEY (book_id) REFERENCES books(id) ON DELETE SET NULL",
            "FK_reminders_users_sent_by_user_id|FOREIGN KEY (sent_by_user_id) REFERENCES users(id) ON DELETE RESTRICT",
            "FK_reminders_users_user_id|FOREIGN KEY (user_id) REFERENCES users(id) ON DELETE CASCADE"
        }, await ReadRowsAsync(context, """
            SELECT con.conname || '|' || pg_get_constraintdef(con.oid)
            FROM pg_constraint con JOIN pg_namespace n ON n.oid = con.connamespace
            WHERE n.nspname = 'public' AND con.contype = 'f' ORDER BY 1
            """));

        await context.Database.ExecuteSqlRawAsync("INSERT INTO users (id, full_name, email, password_hash) VALUES (1, 'Reader', 'reader@example.com', 'hash')");
        await AssertPostgresErrorAsync(context, "INSERT INTO users (id, full_name, email, password_hash) VALUES (2, 'Other', 'reader@example.com', 'hash')", PostgresErrorCodes.UniqueViolation, "idx_unique_active_user_email");
        await AssertPostgresErrorAsync(context, "INSERT INTO users (id, full_name, email, password_hash) VALUES (2, 'Other', 'other@example.com', NULL)", PostgresErrorCodes.NotNullViolation, null);
        await context.Database.ExecuteSqlRawAsync("UPDATE users SET deleted_at = CURRENT_TIMESTAMP WHERE id = 1");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO users (id, full_name, email, password_hash) VALUES (2, 'Other', 'reader@example.com', 'hash')");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO books (id, title, author) VALUES (1, 'Book', 'Author')");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO borrowed_books (id, book_id, user_id, due_date) VALUES (1, 1, 2, CURRENT_TIMESTAMP)");
        await AssertPostgresErrorAsync(context, "INSERT INTO borrowed_books (id, book_id, user_id, due_date) VALUES (2, 1, 2, CURRENT_TIMESTAMP)", PostgresErrorCodes.UniqueViolation, "idx_one_active_borrow_per_book");
        await context.Database.ExecuteSqlRawAsync("UPDATE borrowed_books SET returned_at = CURRENT_TIMESTAMP, returned_by_user_id = 2 WHERE id = 1");
        await context.Database.ExecuteSqlRawAsync("INSERT INTO borrowed_books (id, book_id, user_id, due_date) VALUES (2, 1, 2, CURRENT_TIMESTAMP)");
        await AssertPostgresErrorAsync(context, "UPDATE borrowed_books SET returned_by_user_id = 999 WHERE id = 1", PostgresErrorCodes.ForeignKeyViolation, "FK_borrowed_books_users_returned_by_user_id");
        await AssertPostgresErrorAsync(context, "DELETE FROM users WHERE id = 2", PostgresErrorCodes.ForeignKeyViolation, "FK_borrowed_books_users_returned_by_user_id");
    }

    [Fact]
    public async Task StartupInitialization_CanRunTwiceWithoutChangingSchemaOrData()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDbContext<LibraryDbContext>(options => options.UseNpgsql(_container!.GetConnectionString()));
        builder.Services.AddSingleton(TimeProvider.System);
        await using var app = builder.Build();

        await app.MigrateDatabaseAsync();
        await using var context = CreateContext();
        Assert.Equal(500, await context.Books.CountAsync());
        context.Users.Add(new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash" });
        var book = await context.Books.OrderBy(b => b.Id).FirstAsync();
        book.Title = "Preserved title";
        await context.SaveChangesAsync();
        var beforeSchema = await ReadSchemaAsync(context);
        var beforeData = await ReadDataAsync(context);
        var beforeHistory = (await context.Database.GetAppliedMigrationsAsync()).ToArray();

        await app.MigrateDatabaseAsync();

        Assert.Equal(beforeSchema, await ReadSchemaAsync(context));
        Assert.Equal(beforeData, await ReadDataAsync(context));
        Assert.Equal(beforeHistory, await context.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
    }

    private static async Task AssertPostgresErrorAsync(LibraryDbContext context, string sql, string sqlState, string? constraint)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync(sql));
        Assert.Equal(sqlState, error.SqlState);
        if (constraint is not null)
            Assert.Equal(constraint, error.ConstraintName);
    }

    private static Task<string[]> ReadSchemaAsync(LibraryDbContext context) => ReadRowsAsync(context, """
        SELECT 'column|' || c.relname || '|' || a.attname || '|' || format_type(a.atttypid, a.atttypmod) || '|' || a.attnotnull || '|' || a.attidentity::text || '|' || COALESCE(pg_get_expr(d.adbin, d.adrelid), '')
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid
        LEFT JOIN pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
        WHERE n.nspname = 'public' AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
        UNION ALL
        SELECT 'index|' || indexname || '|' || indexdef FROM pg_indexes WHERE schemaname = 'public'
        UNION ALL
        SELECT 'constraint|' || con.conname || '|' || pg_get_constraintdef(con.oid) FROM pg_constraint con JOIN pg_namespace n ON n.oid = con.connamespace WHERE n.nspname = 'public'
        ORDER BY 1
        """);

    private static Task<string[]> ReadDataAsync(LibraryDbContext context) => ReadRowsAsync(context, """
        SELECT 'books|' || COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.id)::text, '') FROM books t
        UNION ALL SELECT 'users|' || COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.id)::text, '') FROM users t
        UNION ALL SELECT 'loans|' || COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.id)::text, '') FROM borrowed_books t
        UNION ALL SELECT 'reminders|' || COALESCE(jsonb_agg(to_jsonb(t) ORDER BY t.id)::text, '') FROM reminders t
        UNION ALL SELECT 'sequences|' || COALESCE(jsonb_agg(to_jsonb(s) ORDER BY s.sequencename)::text, '') FROM pg_sequences s WHERE s.schemaname = 'public'
        ORDER BY 1
        """);

    private static async Task<string[]> ReadRowsAsync(LibraryDbContext context, string sql)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(reader.GetString(0));
            return rows.ToArray();
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }
}
