using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Validation;

namespace LibraryReference.Api.Tests;

public sealed class RequestValidatorsTests
{
    [Fact]
    public void RegistrationAndLogin_PreservePasswordWhitespace()
    {
        const string password = "  secret  ";
        var registration = RequestValidators.ValidateNewAccount("Name", "user@example.com", password);
        var login = RequestValidators.ValidateLogin("user@example.com", password);

        Assert.True(registration.TryGetValue(out var registered));
        Assert.True(login.TryGetValue(out var loggedIn));
        Assert.Equal(password, registered.Password);
        Assert.Equal(password, loggedIn.Password);
    }

    [Theory]
    [InlineData("a@")]
    [InlineData("@example.com")]
    [InlineData("a@@example.com")]
    [InlineData("Person <a@example.com>")]
    [InlineData("a b@example.com")]
    public void Email_InvalidSyntax_IsRejected(string email)
    {
        var result = RequestValidators.ValidateLogin(email, "secret");

        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData("person@example.com")]
    [InlineData(" person+tag@library.local ")]
    public void Email_ValidSyntax_IsAcceptedAndTrimmed(string email)
    {
        var result = RequestValidators.ValidateLogin(email, "secret");

        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(email.Trim(), value.Email);
    }

    [Fact]
    public void Book_AccumulatesLengthAndYearErrors()
    {
        var result = RequestValidators.ValidateBook(new string('t', 256), new string('a', 256), 10000);
        var messages = result.Match(_ => Array.Empty<string>(), errors => errors.Select(e => e.Message).ToArray());

        Assert.Equal(3, messages.Length);
        Assert.Contains(messages, m => m.Contains("title must be at most 255"));
        Assert.Contains(messages, m => m.Contains("author must be at most 255"));
        Assert.Contains(messages, m => m.Contains("publication year"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(9999, true)]
    [InlineData(10000, false)]
    public void PublicationYear_ValidatesBoundaries(int? year, bool expectedValid)
    {
        Assert.Equal(expectedValid, RequestValidators.ValidateBook("Title", "Author", year).IsSuccess);
    }

    [Fact]
    public void ColumnLimits_CountUnicodeCharactersAndApplyToProfilesAndRegistration()
    {
        var exactly255 = string.Concat(Enumerable.Repeat("\U0001F600", 255));
        var tooLong = exactly255 + "a";
        Assert.True(RequestValidators.ValidateBook(exactly255, exactly255, null).IsSuccess);
        Assert.False(RequestValidators.ValidateBook(tooLong, "Author", null).IsSuccess);
        Assert.True(RequestValidators.ValidateUserProfile(exactly255, "user@example.com").IsSuccess);
        Assert.False(RequestValidators.ValidateUserProfile(tooLong, "user@example.com").IsSuccess);
        Assert.False(RequestValidators.ValidateNewAccount(tooLong, "user@example.com", "secret").IsSuccess);
        Assert.False(RequestValidators.ValidateLogin(new string('a', 250) + "@example.com", "secret").IsSuccess);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void Reminder_ValidatesOptionalBookId(int? bookId, bool expectedValid)
    {
        Assert.Equal(expectedValid, RequestValidators.ValidateReminder(new SendReminderRequest(1, "message", bookId)).IsSuccess);
    }

    [Theory]
    [InlineData(0, true, 14)]
    [InlineData(1, true, 1)]
    [InlineData(365, true, 365)]
    [InlineData(-1, false, 0)]
    [InlineData(366, false, 0)]
    [InlineData(int.MaxValue, false, 0)]
    public void Borrow_ValidatesLoanDaysBoundaries(int days, bool expectedValid, int expectedResolved)
    {
        var result = RequestValidators.ValidateBorrow(new BorrowBookRequest(1, days));
        Assert.Equal(expectedValid, result.IsSuccess);
        if (expectedValid)
        {
            Assert.True(result.TryGetValue(out var value));
            Assert.Equal(expectedResolved, value.Days);
        }
    }

    [Fact]
    public void FreeTextFieldsAndPassword_EnforceMaximumLengths()
    {
        Assert.True(RequestValidators.ValidateBook("Title", "Author", 2026, new string('d', RequestValidators.MaximumDescriptionLength)).IsSuccess);
        Assert.False(RequestValidators.ValidateBook("Title", "Author", 2026, new string('d', RequestValidators.MaximumDescriptionLength + 1)).IsSuccess);

        Assert.True(RequestValidators.ValidateReminder(new SendReminderRequest(1, new string('m', RequestValidators.MaximumReminderMessageLength))).IsSuccess);
        Assert.False(RequestValidators.ValidateReminder(new SendReminderRequest(1, new string('m', RequestValidators.MaximumReminderMessageLength + 1))).IsSuccess);

        Assert.True(RequestValidators.ValidateNewAccount("Name", "user@example.com", new string('p', RequestValidators.MaximumPasswordLength)).IsSuccess);
        Assert.False(RequestValidators.ValidateNewAccount("Name", "user@example.com", new string('p', RequestValidators.MaximumPasswordLength + 1)).IsSuccess);
    }

    [Theory]
    [InlineData(null, null, true, null, null)]
    [InlineData(1, 20, true, 1, 20)]
    [InlineData(2, null, true, 2, 50)]
    [InlineData(null, 10, true, 1, 10)]
    [InlineData(0, 10, false, null, null)]
    [InlineData(1, 0, false, null, null)]
    [InlineData(1, 201, false, null, null)]
    public void Pagination_ValidatesBoundaries(int? page, int? pageSize, bool expectedValid, int? expectedPage, int? expectedPageSize)
    {
        var result = RequestValidators.ValidatePagination(page, pageSize);
        Assert.Equal(expectedValid, result.IsSuccess);
        if (expectedValid)
        {
            Assert.True(result.TryGetValue(out var value));
            Assert.Equal(expectedPage, value.Page);
            Assert.Equal(expectedPageSize, value.PageSize);
        }
    }
}
