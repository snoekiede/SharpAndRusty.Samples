using LibraryReference.Api.Data;
using LibraryReference.Api.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace LibraryReference.Api.Tests.Integration;

/// <summary>
/// Starts a throwaway PostgreSQL container and applies the real EF migrations.
/// If Docker is not available, <see cref="IsAvailable"/> is false and tests return early.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private string _connectionString = string.Empty;

    public bool IsAvailable { get; private set; }

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await _container.StartAsync();
            _connectionString = _container.GetConnectionString();

            await using var context = CreateContext();
            await context.Database.MigrateAsync();
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Skipping PostgreSQL integration tests: {ex.Message}");
            IsAvailable = false;
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Each concurrent operation needs its own context, exactly like one HTTP request would.</summary>
    public LibraryDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<LibraryDbContext>()
            .UseNpgsql(_connectionString)
            .Options;
        return new LibraryDbContext(options);
    }

    public EfLibraryRepository CreateRepository(out LibraryDbContext context)
    {
        context = CreateContext();
        return new EfLibraryRepository(context, TimeProvider.System);
    }

    public async Task ResetAsync()
    {
        await using var context = CreateContext();
        await context.Database.ExecuteSqlRawAsync(
            "TRUNCATE TABLE reminders, borrowed_books, books, users RESTART IDENTITY CASCADE");
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
