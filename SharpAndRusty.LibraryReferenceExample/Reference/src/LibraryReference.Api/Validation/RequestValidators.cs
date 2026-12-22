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
    public const int MaximumLoanDays = 365;
    public const int MinimumPasswordLength = 6;
    public const int MaximumPasswordLength = 128;
    public const int MaximumColumnLength = 255;
    public const int MaximumDescriptionLength = 4000;
    public const int MaximumReminderMessageLength = 2000;
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;

    public static Result<int, Error> ValidatePositiveId(int id, string label = "id") =>
        id > 0
            ? Result<int, Error>.Ok(id)
            : Result<int, Error>.Err(Error.New($"{label} must be a positive integer", ErrorKind.InvalidInput));

    public static Validation<(string Title, string Author, int? YearOfPublication, string? Description), Error> ValidateBook(
        string? title,
        string? author,
        int? yearOfPublication,
        string? description = null) =>
        ValidationExtensions.Apply(
            ValidateColumn(title, "title"),
            ValidateColumn(author, "author"),
            ValidatePublicationYear(yearOfPublication),
            ValidateOptionalText(description, "description", MaximumDescriptionLength),
            static (validTitle, validAuthor, validYear, validDescription) => (validTitle, validAuthor, validYear, validDescription));

    public static Validation<(int? Page, int? PageSize), Error> ValidatePagination(int? page, int? pageSize)
    {
        if (page is null && pageSize is null)
        {
            return Validation<(int? Page, int? PageSize), Error>.Valid((null, null));
        }

        var resolvedPage = page ?? 1;
        var resolvedPageSize = pageSize ?? DefaultPageSize;

        return ValidationExtensions.Apply(
            resolvedPage >= 1
                ? Validation<int, Error>.Valid(resolvedPage)
                : Validation<int, Error>.Invalid(Error.New("page must be at least 1", ErrorKind.InvalidInput)),
            resolvedPageSize is >= 1 and <= MaximumPageSize
                ? Validation<int, Error>.Valid(resolvedPageSize)
                : Validation<int, Error>.Invalid(Error.New($"pageSize must be between 1 and {MaximumPageSize}", ErrorKind.InvalidInput)),
            static (p, ps) => ((int?)p, (int?)ps));
    }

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

    public static Validation<(int UserId, string Message), Error> ValidateReminder(SendReminderRequest request) =>
        ValidationExtensions.Apply(
            ValidatePositive(request.UserId, "userId must be a positive integer"),
            ValidateRequiredText(request.Message, "reminder message", MaximumReminderMessageLength),
            ValidateOptionalBookId(request.BookId),
            static (userId, message, _) => (userId, message));

    private static Validation<string, Error> ValidateRequiredText(string? value, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Validation<string, Error>.Invalid(Error.New($"{label} is required", ErrorKind.InvalidInput));
        }

        var trimmed = value.Trim();
        return trimmed.EnumerateRunes().Count() > maxLength
            ? Validation<string, Error>.Invalid(Error.New($"{label} must be at most {maxLength} characters", ErrorKind.InvalidInput))
            : Validation<string, Error>.Valid(trimmed);
    }

    private static Validation<string?, Error> ValidateOptionalText(string? value, string label, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Validation<string?, Error>.Valid(null);
        }

        var trimmed = value.Trim();
        return trimmed.EnumerateRunes().Count() > maxLength
            ? Validation<string?, Error>.Invalid(Error.New($"{label} must be at most {maxLength} characters", ErrorKind.InvalidInput))
            : Validation<string?, Error>.Valid(trimmed);
    }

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

        if (password.Length > MaximumPasswordLength)
        {
            return Validation<string, Error>.Invalid(
                Error.New($"password must be at most {MaximumPasswordLength} characters", ErrorKind.InvalidInput));
        }

        return Validation<string, Error>.Valid(password);
    }

    private static Validation<int, Error> ValidatePositive(int value, string message) =>
        value > 0
            ? Validation<int, Error>.Valid(value)
            : Validation<int, Error>.Invalid(Error.New(message, ErrorKind.InvalidInput));

    private static Validation<int, Error> ValidateLoanDays(int days)
    {
        if (days < 0)
        {
            return Validation<int, Error>.Invalid(Error.New("days cannot be negative", ErrorKind.InvalidInput));
        }

        if (days > MaximumLoanDays)
        {
            return Validation<int, Error>.Invalid(Error.New($"days must be at most {MaximumLoanDays}", ErrorKind.InvalidInput));
        }

        return Validation<int, Error>.Valid(days == 0 ? DefaultLoanDays : days);
    }
}
