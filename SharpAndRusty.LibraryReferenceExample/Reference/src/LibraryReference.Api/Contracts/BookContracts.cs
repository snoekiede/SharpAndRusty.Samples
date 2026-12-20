using System.Text.Json.Serialization;
using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Contracts;

public sealed record CreateBookRequest(
    string Title,
    string Author,
    string? Description = null,
    int? YearOfPublication = null);

/// <summary>Request to update a book.</summary>
/// <param name="Title">The book title.</param>
/// <param name="Author">The book author.</param>
/// <param name="Description">Optional description.</param>
/// <param name="YearOfPublication">Optional publication year.</param>
/// <param name="Version">Optional row version from a previous <see cref="BookResponse"/>. When supplied, the update is rejected with 409 if the book changed since it was read.</param>
public sealed record UpdateBookRequest(
    string Title,
    string Author,
    string? Description = null,
    int? YearOfPublication = null,
    uint? Version = null);

public sealed record BookResponse(
    int Id,
    string Title,
    string Author,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? YearOfPublication,
    bool Available,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    uint Version)
{
    public static BookResponse FromEntity(Book book) => new(
        book.Id,
        book.Title,
        book.Author,
        book.Description,
        book.YearOfPublication,
        book.Available,
        book.CreatedAt,
        book.UpdatedAt,
        book.Version);
}
