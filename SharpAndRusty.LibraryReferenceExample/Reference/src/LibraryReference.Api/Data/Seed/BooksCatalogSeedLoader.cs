using System.Reflection;
using System.Text.Json;
using Esox.SharpAndRusty.Types;

namespace LibraryReference.Api.Data.Seed;

public sealed record BookSeedItem(
    string Title,
    string Author,
    string? Description,
    int? YearOfPublication);

public static class BooksCatalogSeedLoader
{
    private const string ResourceName = "LibraryReference.Api.Data.Seed.BooksCatalogSeed.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static Result<IReadOnlyList<BookSeedItem>, Error> Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourceName);

        if (stream is null)
        {
            return Result<IReadOnlyList<BookSeedItem>, Error>.Err(
                Error.New($"Embedded seed resource '{ResourceName}' was not found", ErrorKind.NotFound));
        }

        return Result<IReadOnlyList<BookSeedItem>, Error>.Try(
            () =>
            {
                var items = JsonSerializer.Deserialize<List<BookSeedItem>>(stream, JsonOptions);
                return (IReadOnlyList<BookSeedItem>)(items ?? []);
            },
            ex => Error.FromException(ex).WithContext("Failed to deserialize books catalog seed JSON"));
    }
}
