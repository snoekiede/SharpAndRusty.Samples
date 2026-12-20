using System.Text.Json.Serialization;
using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Contracts;

public sealed record CreateBookRequest(
    string Title,
    string Author,
    string? Description = null,
    int? YearOfPublication = null);

public sealed record UpdateBookRequest(
    string Title,
    string Author,
    string? Description = null,
    int? YearOfPublication = null);

public sealed record BookResponse(
    int Id,
    string Title,
    string Author,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? YearOfPublication,
    bool Available,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static BookResponse FromEntity(Book book) => new(
        book.Id,
        book.Title,
        book.Author,
        book.Description,
        book.YearOfPublication,
        book.Available,
        book.CreatedAt,
        book.UpdatedAt);
}
