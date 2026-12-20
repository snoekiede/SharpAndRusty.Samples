using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;

namespace LibraryReference.Api.Contracts;

public sealed record BorrowBookRequest(
    int BookId,
    int Days = 0);

public sealed record ReturnBookRequest(
    int BookId);

public sealed record BorrowRecordResponse(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt)
{
    public static BorrowRecordResponse FromEntity(BorrowedBook record) => new(
        record.Id,
        record.BookId,
        record.UserId,
        record.BorrowedAt,
        record.DueDate,
        record.ReturnedAt);
}

public sealed record ReturnRecordResponse(
    int Id,
    int BookId,
    int UserId,
    int? ReturnedByUserId,
    string Message)
{
    public static ReturnRecordResponse FromEntity(BorrowedBook record, string message) => new(
        record.Id,
        record.BookId,
        record.UserId,
        record.ReturnedByUserId,
        message);
}

public sealed record BorrowedBookRowResponse(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt,
    string Title,
    string Author)
{
    public static BorrowedBookRowResponse FromRow(BorrowedBookRow row) => new(
        row.Id,
        row.BookId,
        row.UserId,
        row.BorrowedAt,
        row.DueDate,
        row.ReturnedAt,
        row.Title,
        row.Author);
}

public sealed record OverdueBookRowResponse(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt,
    string Title,
    string Author,
    string FullName,
    string Email)
{
    public static OverdueBookRowResponse FromRow(OverdueBookRow row) => new(
        row.Id,
        row.BookId,
        row.UserId,
        row.BorrowedAt,
        row.DueDate,
        row.ReturnedAt,
        row.Title,
        row.Author,
        row.UserFullName,
        row.UserEmail);
}

public sealed record HistoryRowResponse(
    int Id,
    int BookId,
    int UserId,
    DateTimeOffset BorrowedAt,
    DateTimeOffset DueDate,
    DateTimeOffset? ReturnedAt,
    string Title,
    string Author)
{
    public static HistoryRowResponse FromRow(BorrowedBookRow row) => new(
        row.Id,
        row.BookId,
        row.UserId,
        row.BorrowedAt,
        row.DueDate,
        row.ReturnedAt,
        row.Title,
        row.Author);
}
