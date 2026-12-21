using Esox.SharpAndRusty.Extensions;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Seed;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data;

public static class DatabaseInitializer
{
    /// <summary>
    /// Applies pending EF Core migrations and seeds the 500-book CS &amp; Math catalogue if empty.
    /// Leaves the users table empty so the initial librarian sign-up flow runs on first launch.
    /// </summary>
    public static async Task MigrateDatabaseAsync(this WebApplication app, CancellationToken ct = default)
    {
        using var scope = app.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<LibraryDbContext>>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var strategy = dbContext.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            logger.LogInformation("Applying EF Core migrations to PostgreSQL...");
            await dbContext.Database.MigrateAsync(ct);

            if (!await dbContext.Books.AnyAsync(ct))
            {
                var seedResult = BooksCatalogSeedLoader.Load();
                var seeded = await seedResult.Match(
                    async items =>
                    {
                        var now = timeProvider.GetUtcNow();
                        var books = items.Select(item => new Book
                        {
                            Title = item.Title,
                            Author = item.Author,
                            Description = item.Description,
                            YearOfPublication = item.YearOfPublication,
                            Available = true,
                            CreatedAt = now,
                            UpdatedAt = now
                        });

                        await dbContext.Books.AddRangeAsync(books, ct);
                        await dbContext.SaveChangesAsync(ct);
                        logger.LogInformation("Seeded {Count} computer science and mathematics books.", items.Count);
                        return true;
                    },
                    seedError =>
                    {
                        logger.LogError("Failed to load book seed catalog: {Error}", seedError.GetFullMessage());
                        return Task.FromResult(false);
                    });
                if (!seeded)
                {
                    return;
                }
            }

            logger.LogInformation("Database initialization complete.");
        });
    }
}
