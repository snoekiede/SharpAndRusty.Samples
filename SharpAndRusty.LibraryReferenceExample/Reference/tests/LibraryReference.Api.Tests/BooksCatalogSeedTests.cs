using LibraryReference.Api.Data.Seed;

namespace LibraryReference.Api.Tests;

public sealed class BooksCatalogSeedTests
{
    [Fact]
    public void Load_ReturnsExactly500UniqueValidCsAndMathBooks()
    {
        var result = BooksCatalogSeedLoader.Load();

        Assert.True(result.IsSuccess);
        var books = result.UnwrapOr([]);
        Assert.Equal(500, books.Count);

        var distinctTitles = books.Select(b => b.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Assert.Equal(500, distinctTitles);

        Assert.All(books, book =>
        {
            Assert.False(string.IsNullOrWhiteSpace(book.Title));
            Assert.False(string.IsNullOrWhiteSpace(book.Author));
            Assert.False(string.IsNullOrWhiteSpace(book.Description));
            Assert.NotNull(book.YearOfPublication);
            Assert.InRange(book.YearOfPublication!.Value, 1600, 2026);
        });
    }
}
