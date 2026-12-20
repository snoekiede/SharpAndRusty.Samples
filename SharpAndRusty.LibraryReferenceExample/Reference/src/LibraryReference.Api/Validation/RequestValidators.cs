using System.Net.Mail;
using System.Text;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;

namespace LibraryReference.Api.Validation;

/// <summary>
/// Applicative request validators using <see cref="Validation{T, E}"/> so callers receive
/// every validation failure in a single response instead of failing on the first field.
/// </summary>
public static class RequestValidators
{
    public const int DefaultLoanDays = 14;
    public const int MinimumPasswordLength = 6;
    public const int MaximumColumnLength = 255;

    public static Result<int, Error> ValidatePositiveId(int id, string label = "id") =>
        id > 0
            ? Result<int, Error>.Ok(id)
            : Result<int, Error>.Err(Error.New($"{label} must be a positive integer", ErrorKind.InvalidInput));

    public static Validation<(string Title, string Author, int? YearOfPublication), Error> ValidateBook(string? title, string? author, int? yearOfPublication) =>
        ValidationExtensions.Apply(
            ValidateColumn(title, "title"),
            ValidateColumn(author, "author"),
            ValidatePublicationYear(yearOfPublication),
            static (validTitle, validAuthor, validYear) => (validTitle, validAuthor, validYear));

    public static Validation<(string FullName, string Email), Error> ValidateUserProfile(string? fullName, string? email) =>
        ValidationExtensions.Apply(
            ValidateColumn(fullName, "full name"),
            ValidateEmail(email),
            static (validName, validEmail) => (validName, validEmail));

    public static Validation<(string FullName, string Email, string Password), Error> ValidateNewAccount(
        string? fullName,
        string? email,
        string? password) =>
        ValidationExtensions.Apply(
            ValidateColumn(fullName, "full name"),
            ValidateEmail(email),
            ValidatePassword(password),
            static (validName, validEmail, validPassword) => (validName, validEmail, validPassword));

    public static Validation<(string Email, string Password), Error> ValidateLogin(string? email, string? password) =>
        ValidationExtensions.Apply(
            ValidateEmail(email),
            ValidateLoginPassword(password),
            static (validEmail, validPassword) => (validEmail, validPassword));

    public static Validation<(int BookId, int Days), Error> ValidateBorrow(BorrowBookRequest request) =>
        ValidationExtensions.Apply(
            ValidatePositive(request.BookId, "bookId must be a positive integer"),
            ValidateLoanDays(request.Days),
            static (bookId, days) => (bookId, days));

    public static Validation<int, Error> ValidateReturn(ReturnBookRequest request) =>
        ValidatePositive(request.BookId, "bookId must be a positive integer");

    public static Validation<(int BookId, int ReaderUserId), Error> ValidateReturnOnBehalf(int bookId, int readerUserId) =>
        ValidationExtensions.Apply(
            ValidatePositive(bookId, "bookId must be a positive integer"),
            ValidatePositive(readerUserId, "userId must be a positive integer"),
            static (validBookId, validUserId) => (validBookId, validUserId));

    public static Validation<(int UserId, string Message), Error> ValidateReminder(SendReminderRequest request) =>
        ValidationExtensions.Apply(
            ValidatePositive(request.UserId, "userId must be a positive integer"),
            ValidateRequired(request.Message, "reminder message is required"),
            ValidateOptionalBookId(request.BookId),
            static (userId, message, _) => (userId, message));

    private static Validation<string, Error> ValidateRequired(string? value, string message) =>
        string.IsNullOrWhiteSpace(value)
            ? Validation<string, Error>.Invalid(Error.New(message, ErrorKind.InvalidInput))
            : Validation<string, Error>.Valid(value.Trim());

    private static Validation<string, Error> ValidateColumn(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Validation<string, Error>.Invalid(Error.New($"{label} is required", ErrorKind.InvalidInput));
        }

        var trimmed = value.Trim();
        return trimmed.EnumerateRunes().Count() > MaximumColumnLength
            ? Validation<string, Error>.Invalid(Error.New($"{label} must be at most {MaximumColumnLength} characters", ErrorKind.InvalidInput))
            : Validation<string, Error>.Valid(trimmed);
    }

    private static Validation<string, Error> ValidateEmail(string? email)
    {
        var validated = ValidateColumn(email, "email");
        return validated.Match(
            value => MailAddress.TryCreate(value, out var address) &&
                     string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase) &&
                     !value.Any(char.IsWhiteSpace)
                ? Validation<string, Error>.Valid(value)
                : Validation<string, Error>.Invalid(Error.New("email must be a valid email address", ErrorKind.InvalidInput)),
            errors => Validation<string, Error>.Invalid(errors));
    }

    private static Validation<int?, Error> ValidatePublicationYear(int? year) =>
        year is null or >= 1 and <= 9999
            ? Validation<int?, Error>.Valid(year)
            : Validation<int?, Error>.Invalid(Error.New("publication year must be between 1 and 9999", ErrorKind.InvalidInput));

    private static Validation<int?, Error> ValidateOptionalBookId(int? bookId) =>
        bookId is null or > 0
            ? Validation<int?, Error>.Valid(bookId)
            : Validation<int?, Error>.Invalid(Error.New("bookId must be a positive integer", ErrorKind.InvalidInput));

    private static Validation<string, Error> ValidateLoginPassword(string? password) =>
        string.IsNullOrWhiteSpace(password)
            ? Validation<string, Error>.Invalid(Error.New("password is required", ErrorKind.InvalidInput))
            : Validation<string, Error>.Valid(password);

    private static Validation<string, Error> ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return Validation<string, Error>.Invalid(Error.New("password is required", ErrorKind.InvalidInput));
        }

        if (password.Length < MinimumPasswordLength)
        {
            return Validation<string, Error>.Invalid(
                Error.New($"password must be at least {MinimumPasswordLength} characters", ErrorKind.InvalidInput));
        }

        return Validation<string, Error>.Valid(password);
    }

    private static Validation<int, Error> ValidatePositive(int value, string message) =>
        value > 0
            ? Validation<int, Error>.Valid(value)
            : Validation<int, Error>.Invalid(Error.New(message, ErrorKind.InvalidInput));

    private static Validation<int, Error> ValidateLoanDays(int days) =>
        days < 0
            ? Validation<int, Error>.Invalid(Error.New("days cannot be negative", ErrorKind.InvalidInput))
            : Validation<int, Error>.Valid(days == 0 ? DefaultLoanDays : days);
}
