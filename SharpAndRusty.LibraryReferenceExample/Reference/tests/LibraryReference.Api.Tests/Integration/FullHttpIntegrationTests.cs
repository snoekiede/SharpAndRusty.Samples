using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using LibraryReference.Api.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class FullHttpIntegrationTests(PostgresFixture postgres)
{
    private const string Password = "Integration-password-123";

    [Fact]
    public async Task Bootstrap_RequiresSecretAndIsOneTime_AndRegistrationRequiresBootstrap()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;

        using (var status = await client.GetAsync("/auth/status"))
            Assert.False((await ReadAsync<AuthStatusResponse>(status, HttpStatusCode.OK)).Initialized);
        using (var early = await client.PostAsJsonAsync("/auth/register", Account("early@example.com")))
            await AssertProblemAsync(early, HttpStatusCode.BadRequest);
        using (var missing = await client.PostAsJsonAsync("/auth/setup", Account("librarian@example.com")))
            await AssertProblemAsync(missing, HttpStatusCode.Unauthorized);
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/auth/setup") { Content = JsonContent.Create(Account("librarian@example.com")) })
        {
            request.Headers.Add("X-Setup-Secret", "incorrect");
            using var invalid = await client.SendAsync(request);
            await AssertProblemAsync(invalid, HttpStatusCode.Unauthorized);
        }
        await using (var before = app.CreateContext())
        {
            Assert.Equal(500, await before.Books.CountAsync());
            Assert.Equal(0, await before.Users.CountAsync());
        }

        var librarian = await SetupAsync(client);
        Assert.Equal("Librarian", librarian.User.Role);
        using (var status = await client.GetAsync("/auth/status"))
            Assert.True((await ReadAsync<AuthStatusResponse>(status, HttpStatusCode.OK)).Initialized);
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/auth/setup") { Content = JsonContent.Create(Account("another@example.com")) })
        {
            request.Headers.Add("X-Setup-Secret", HttpApplicationFixture.BootstrapSecret);
            using var second = await client.SendAsync(request);
            await AssertProblemAsync(second, HttpStatusCode.Conflict);
        }
        await using var verify = app.CreateContext();
        Assert.Single(await verify.Users.ToListAsync());
    }

    [Fact]
    public async Task RegistrationAndLogin_UseHashedPasswords_RejectDuplicatesAndBadCredentials()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        await SetupAsync(client);
        var reader = await RegisterAsync(client, "reader@example.com");
        Assert.Equal("Reader", reader.User.Role);
        Assert.False(string.IsNullOrWhiteSpace(reader.Token));

        using (var duplicate = await client.PostAsJsonAsync("/auth/register", Account("READER@example.com")))
            await AssertProblemAsync(duplicate, HttpStatusCode.Conflict);
        foreach (var email in new[] { "reader@example.com", "missing@example.com" })
        {
            using var bad = await client.PostAsJsonAsync("/auth/login", new { email, password = "wrong-password" });
            var problem = await AssertProblemAsync(bad, HttpStatusCode.Unauthorized);
            Assert.Equal("Invalid email or password", problem.Detail);
        }
        using (var login = await client.PostAsJsonAsync("/auth/login", new { email = "READER@example.com", password = Password }))
        {
            var signedIn = await ReadAsync<AuthResponse>(login, HttpStatusCode.OK);
            Assert.Equal(reader.User.Id, signedIn.User.Id);
            Assert.DoesNotContain(Password, await login.Content.ReadAsStringAsync());
            Authenticate(client, signedIn.Token);
        }
        using (var me = await client.GetAsync("/auth/me"))
        {
            var profile = await ReadAsync<UserResponse>(me, HttpStatusCode.OK);
            Assert.Equal(reader.User.Id, profile.Id);
            var body = await me.Content.ReadAsStringAsync();
            Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(reader.Token, body);
        }
        await using var db = app.CreateContext();
        var user = await db.Users.SingleAsync(u => u.Id == reader.User.Id);
        Assert.NotEqual(Password, user.PasswordHash);
        Assert.False(string.IsNullOrWhiteSpace(user.PasswordHash));
        Assert.Equal(2, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Authorization_EnforcesRolesAndInvalidatesTokenAfterDeactivationAndDeletion()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        using (var challenge = await client.PostAsync("/loans/1/return", null))
        {
            var problem = await AssertProblemAsync(challenge, HttpStatusCode.Unauthorized, "application/problem+json");
            Assert.Equal("Authentication required", problem.Title);
            Assert.Contains(challenge.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");
        }
        var librarian = await SetupAsync(client);
        var reader = await RegisterAsync(client, "reader@example.com");
        Authenticate(client, reader.Token);
        using (var forbidden = await client.GetAsync("/users"))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var forbidden = await client.PostAsJsonAsync("/books", new { title = "Denied", author = "Author" }))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Authenticate(client, librarian.Token);
        using (var deactivated = await client.PostAsync($"/users/{reader.User.Id}/deactivate", null))
            Assert.False((await ReadAsync<UserResponse>(deactivated, HttpStatusCode.OK)).IsActive);
        Authenticate(client, reader.Token);
        using (var rejected = await client.GetAsync("/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        using (var login = await client.PostAsJsonAsync("/auth/login", new { email = "reader@example.com", password = Password }))
            await AssertProblemAsync(login, HttpStatusCode.Forbidden);
        Authenticate(client, librarian.Token);
        using (var activated = await client.PostAsync($"/users/{reader.User.Id}/activate", null))
            Assert.True((await ReadAsync<UserResponse>(activated, HttpStatusCode.OK)).IsActive);
        var freshLogin = await LoginAsync(client, "reader@example.com");
        Authenticate(client, freshLogin.Token);
        using (var me = await client.GetAsync("/auth/me"))
            Assert.Equal(reader.User.Id, (await ReadAsync<UserResponse>(me, HttpStatusCode.OK)).Id);
        Authenticate(client, librarian.Token);
        using (var deleted = await client.DeleteAsync($"/users/{reader.User.Id}"))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Authenticate(client, reader.Token);
        using (var rejected = await client.GetAsync("/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        await using var db = app.CreateContext();
        var user = await db.Users.SingleAsync(u => u.Id == reader.User.Id);
        Assert.False(user.IsActive);
        Assert.NotNull(user.DeletedAt);
        Assert.False(await db.Books.AnyAsync(b => b.Title == "Denied"));
    }

    [Fact]
    public async Task ExpiredRealLoginToken_IsRejectedByProtectedEndpoint()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var client = app.Client;
        await SetupAsync(client);
        await RegisterAsync(client, "reader@example.com");
        using var login = await client.PostAsJsonAsync("/auth/login", new { email = "reader@example.com", password = Password });
        var reader = await ReadAsync<AuthResponse>(login, HttpStatusCode.OK);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(reader.Token);
        Assert.Equal(new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc), token.ValidTo);
        Authenticate(client, reader.Token);
        using var response = await client.GetAsync("/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
    }

    [Fact]
    public async Task LoanLifecycle_TracksAvailabilityHistoryAndDeletionRules()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        var librarian = await SetupAsync(client);
        var reader = await RegisterAsync(client, "reader@example.com");
        Authenticate(client, librarian.Token);
        var book = await CreateBookAsync(client);
        Authenticate(client, reader.Token);
        var loan = await BorrowAsync(client, book.Id);
        Assert.Equal(reader.User.Id, loan.UserId);
        Assert.Equal(TimeSpan.FromDays(14), loan.DueDate - loan.BorrowedAt);
        using (var active = await client.GetAsync("/books/my-borrowed"))
            Assert.Contains(await ReadAsync<BorrowedBookRowResponse[]>(active, HttpStatusCode.OK), x => x.Id == loan.Id);
        using (var unavailable = await client.GetAsync($"/books/{book.Id}"))
            Assert.False((await ReadAsync<BookResponse>(unavailable, HttpStatusCode.OK)).Available);
        using (var duplicate = await client.PostAsJsonAsync("/books/borrow", new { bookId = book.Id }))
            await AssertProblemAsync(duplicate, HttpStatusCode.Conflict);
        Authenticate(client, librarian.Token);
        using (var deleteBook = await client.DeleteAsync($"/books/{book.Id}"))
            await AssertProblemAsync(deleteBook, HttpStatusCode.Conflict);
        using (var deleteUser = await client.DeleteAsync($"/users/{reader.User.Id}"))
            await AssertProblemAsync(deleteUser, HttpStatusCode.Conflict);
        Authenticate(client, reader.Token);
        using (var returned = await client.PostAsync($"/loans/{loan.Id}/return", null))
        {
            var result = await ReadAsync<ReturnRecordResponse>(returned, HttpStatusCode.OK);
            Assert.Equal(reader.User.Id, result.ReturnedByUserId);
        }
        using (var active = await client.GetAsync("/books/my-borrowed"))
            Assert.Empty(await ReadAsync<BorrowedBookRowResponse[]>(active, HttpStatusCode.OK));
        using (var history = await client.GetAsync("/users/me/history"))
            Assert.NotNull(Assert.Single(await ReadAsync<HistoryRowResponse[]>(history, HttpStatusCode.OK)).ReturnedAt);
        Authenticate(client, librarian.Token);
        using (var deletion = await client.DeleteAsync($"/users/{reader.User.Id}"))
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        using (var deletion = await client.DeleteAsync($"/books/{book.Id}"))
            Assert.Equal(HttpStatusCode.NoContent, deletion.StatusCode);
        await using var db = app.CreateContext();
        var storedLoan = await db.BorrowedBooks.SingleAsync(x => x.Id == loan.Id);
        Assert.NotNull(storedLoan.ReturnedAt);
        Assert.Equal(reader.User.Id, storedLoan.ReturnedByUserId);
        var storedBook = await db.Books.SingleAsync(x => x.Id == book.Id);
        Assert.True(storedBook.Available);
        Assert.NotNull(storedBook.DeletedAt);
        Assert.NotNull((await db.Users.SingleAsync(x => x.Id == reader.User.Id)).DeletedAt);
    }

    [Fact]
    public async Task StaleLoanCannotReturnNewBorrow_AndOtherReaderCannotReturnIt()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        var librarian = await SetupAsync(client);
        var firstReader = await RegisterAsync(client, "first@example.com");
        var secondReader = await RegisterAsync(client, "second@example.com");
        Authenticate(client, librarian.Token);
        var book = await CreateBookAsync(client);
        Authenticate(client, firstReader.Token);
        var first = await BorrowAsync(client, book.Id);
        using (var returned = await client.PostAsync($"/loans/{first.Id}/return", null))
            Assert.Equal(firstReader.User.Id, (await ReadAsync<ReturnRecordResponse>(returned, HttpStatusCode.OK)).ReturnedByUserId);
        DateTimeOffset? originalReturnedAt;
        await using (var snapshot = app.CreateContext())
            originalReturnedAt = (await snapshot.BorrowedBooks.SingleAsync(x => x.Id == first.Id)).ReturnedAt;
        Assert.NotNull(originalReturnedAt);
        var second = await BorrowAsync(client, book.Id);
        Assert.NotEqual(first.Id, second.Id);
        Authenticate(client, secondReader.Token);
        using (var unauthorized = await client.PostAsync($"/loans/{second.Id}/return?isLibrarian=true", null))
            await AssertProblemAsync(unauthorized, HttpStatusCode.NotFound, "application/problem+json");
        Authenticate(client, librarian.Token);
        using (var stale = await client.PostAsync($"/loans/{first.Id}/return", null))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict, "application/problem+json");
        await using (var db = app.CreateContext())
        {
            Assert.False((await db.Books.SingleAsync(x => x.Id == book.Id)).Available);
            var original = await db.BorrowedBooks.SingleAsync(x => x.Id == first.Id);
            Assert.Equal(originalReturnedAt, original.ReturnedAt);
            Assert.Equal(firstReader.User.Id, original.ReturnedByUserId);
            var active = await db.BorrowedBooks.SingleAsync(x => x.Id == second.Id);
            Assert.Equal(firstReader.User.Id, active.UserId);
            Assert.Null(active.ReturnedAt);
            Assert.Null(active.ReturnedByUserId);
            Assert.Equal(1, await db.BorrowedBooks.CountAsync(x => x.BookId == book.Id && x.ReturnedAt == null));
        }
        using (var returned = await client.PostAsync($"/loans/{second.Id}/return", null))
            Assert.Equal(librarian.User.Id, (await ReadAsync<ReturnRecordResponse>(returned, HttpStatusCode.OK)).ReturnedByUserId);
        await using var verify = app.CreateContext();
        Assert.True((await verify.Books.SingleAsync(x => x.Id == book.Id)).Available);
        Assert.Equal(librarian.User.Id, (await verify.BorrowedBooks.SingleAsync(x => x.Id == second.Id)).ReturnedByUserId);
    }

    [Fact]
    public async Task FullLifecycle_DeactivatedReaderLoanIsReturnedByLibrarianBeforeDeletion()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        using (var status = await client.GetAsync("/auth/status"))
            Assert.False((await ReadAsync<AuthStatusResponse>(status, HttpStatusCode.OK)).Initialized);
        var setup = await SetupAsync(client);
        using (var repeat = new HttpRequestMessage(HttpMethod.Post, "/auth/setup") { Content = JsonContent.Create(Account("another@example.com")) })
        {
            repeat.Headers.Add("X-Setup-Secret", HttpApplicationFixture.BootstrapSecret);
            using var response = await client.SendAsync(repeat);
            await AssertProblemAsync(response, HttpStatusCode.Conflict);
        }
        var registered = await RegisterAsync(client, "reader@example.com");
        var reader = await LoginAsync(client, "reader@example.com");
        var librarian = await LoginAsync(client, "librarian@example.com");
        Assert.Equal(registered.User.Id, reader.User.Id);
        Assert.Equal(setup.User.Id, librarian.User.Id);
        Assert.NotEqual(reader.Token, librarian.Token);

        Authenticate(client, reader.Token);
        using (var catalogue = await client.GetAsync("/books"))
            Assert.NotEmpty(await ReadAsync<BookResponse[]>(catalogue, HttpStatusCode.OK));
        using (var forbidden = await client.GetAsync("/users"))
        {
            var problem = await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "application/problem+json");
            Assert.Equal("Access forbidden", problem.Title);
        }
        Authenticate(client, librarian.Token);
        var book = await CreateBookAsync(client);
        Authenticate(client, reader.Token);
        var loan = await BorrowAsync(client, book.Id);
        using (var unavailable = await client.GetAsync($"/books/{book.Id}"))
            Assert.False((await ReadAsync<BookResponse>(unavailable, HttpStatusCode.OK)).Available);
        using (var active = await client.GetAsync("/books/my-borrowed"))
            Assert.Contains(await ReadAsync<BorrowedBookRowResponse[]>(active, HttpStatusCode.OK), row => row.Id == loan.Id);

        Authenticate(client, librarian.Token);
        using (var deactivated = await client.PostAsync($"/users/{reader.User.Id}/deactivate", null))
            Assert.False((await ReadAsync<UserResponse>(deactivated, HttpStatusCode.OK)).IsActive);
        Authenticate(client, reader.Token);
        using (var rejected = await client.PostAsync($"/loans/{loan.Id}/return", null))
            await AssertProblemAsync(rejected, HttpStatusCode.Unauthorized, "application/problem+json");
        using (var login = await client.PostAsJsonAsync("/auth/login", new { email = "reader@example.com", password = Password }))
            await AssertProblemAsync(login, HttpStatusCode.Forbidden);
        Authenticate(client, librarian.Token);
        using (var delete = await client.DeleteAsync($"/users/{reader.User.Id}"))
            await AssertProblemAsync(delete, HttpStatusCode.Conflict);
        using (var returned = await client.PostAsync($"/loans/{loan.Id}/return", null))
            Assert.Equal(librarian.User.Id, (await ReadAsync<ReturnRecordResponse>(returned, HttpStatusCode.OK)).ReturnedByUserId);
        using (var available = await client.GetAsync($"/books/{book.Id}"))
            Assert.True((await ReadAsync<BookResponse>(available, HttpStatusCode.OK)).Available);
        using (var active = await client.GetAsync($"/books/user/{reader.User.Id}/borrowed"))
            Assert.Empty(await ReadAsync<BorrowedBookRowResponse[]>(active, HttpStatusCode.OK));
        await using (var db = app.CreateContext())
        {
            var stored = await db.BorrowedBooks.SingleAsync(x => x.Id == loan.Id);
            Assert.NotNull(stored.ReturnedAt);
            Assert.Equal(librarian.User.Id, stored.ReturnedByUserId);
            Assert.False(await db.BorrowedBooks.AnyAsync(x => x.Id == loan.Id && x.ReturnedAt == null));
            Assert.True((await db.Books.SingleAsync(x => x.Id == book.Id)).Available);
            Assert.False((await db.Users.SingleAsync(x => x.Id == reader.User.Id)).IsActive);
        }
        using (var deleted = await client.DeleteAsync($"/users/{reader.User.Id}"))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await using (var db = app.CreateContext())
            Assert.NotNull((await db.Users.SingleAsync(user => user.Id == reader.User.Id)).DeletedAt);
        Authenticate(client, reader.Token);
        using (var rejected = await client.PostAsync($"/loans/{loan.Id}/return", null))
            await AssertProblemAsync(rejected, HttpStatusCode.Unauthorized, "application/problem+json");
    }

    [Fact]
    public async Task BookUpdate_RejectsStaleVersionWithoutOverwritingNewerChanges()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        var librarian = await SetupAsync(client);
        Authenticate(client, librarian.Token);
        var book = await CreateBookAsync(client);
        using (var update = await client.PutAsJsonAsync($"/books/{book.Id}", new { title = "Updated title", author = "Test Author", version = book.Version }))
            Assert.Equal("Updated title", (await ReadAsync<BookResponse>(update, HttpStatusCode.OK)).Title);
        using (var stale = await client.PutAsJsonAsync($"/books/{book.Id}", new { title = "Stale title", author = "Test Author", version = book.Version }))
            await AssertProblemAsync(stale, HttpStatusCode.Conflict);
        using (var get = await client.GetAsync($"/books/{book.Id}"))
            Assert.Equal("Updated title", (await ReadAsync<BookResponse>(get, HttpStatusCode.OK)).Title);
        await using var db = app.CreateContext();
        Assert.Equal("Updated title", (await db.Books.SingleAsync(x => x.Id == book.Id)).Title);
    }

    [Fact]
    public async Task Reminders_ArePrivateAndCanBeReadOnlyByRecipient()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        var librarian = await SetupAsync(client);
        var reader = await RegisterAsync(client, "reader@example.com");
        var other = await RegisterAsync(client, "other@example.com");
        Authenticate(client, librarian.Token);
        var book = await CreateBookAsync(client);
        ReminderResponse reminder;
        using (var send = await client.PostAsJsonAsync("/reminders", new { userId = reader.User.Id, bookId = book.Id, message = "Please return the book" }))
        {
            reminder = await ReadAsync<ReminderResponse>(send, HttpStatusCode.Created);
            Assert.Equal(librarian.User.Id, reminder.SentByUserId);
            Assert.Equal(book.Id, reminder.BookId);
            Assert.Null(reminder.ReadAt);
        }
        Authenticate(client, other.Token);
        using (var list = await client.GetAsync("/reminders/my"))
            Assert.Empty(await ReadAsync<ReminderResponse[]>(list, HttpStatusCode.OK));
        using (var denied = await client.PostAsync($"/reminders/{reminder.Id}/read", null))
            await AssertProblemAsync(denied, HttpStatusCode.NotFound);
        Authenticate(client, reader.Token);
        using (var list = await client.GetAsync("/reminders/my"))
            Assert.Equal(reminder.Id, Assert.Single(await ReadAsync<ReminderResponse[]>(list, HttpStatusCode.OK)).Id);
        using (var read = await client.PostAsync($"/reminders/{reminder.Id}/read", null))
            Assert.NotNull((await ReadAsync<ReminderResponse>(read, HttpStatusCode.OK)).ReadAt);
        await using var db = app.CreateContext();
        var stored = await db.Reminders.SingleAsync(r => r.Id == reminder.Id);
        Assert.Equal(reader.User.Id, stored.UserId);
        Assert.NotNull(stored.ReadAt);
    }

    [Fact]
    public async Task InvalidPayloads_ProduceValidationProblemsWithoutMutatingDatabase()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;
        using (var malformed = await client.PostAsync("/auth/login", new StringContent("{broken", Encoding.UTF8, "application/json")))
            Assert.NotEmpty((await AssertValidationAsync(malformed, "application/problem+json")).Errors);
        using (var invalid = await client.PostAsJsonAsync("/auth/setup", new { fullName = "", email = "bad", password = "123" }))
        {
            var errors = (await AssertValidationAsync(invalid)).Errors.SelectMany(x => x.Value).ToArray();
            Assert.Contains(errors, x => x.Contains("full name is required"));
            Assert.Contains(errors, x => x.Contains("valid email"));
            Assert.Contains(errors, x => x.Contains("at least 6 characters"));
        }
        var librarian = await SetupAsync(client);
        var reader = await RegisterAsync(client, "reader@example.com");
        Authenticate(client, librarian.Token);
        using (var invalid = await client.PostAsJsonAsync("/books", new { title = "", author = "", yearOfPublication = -1 }))
            Assert.NotEmpty((await AssertValidationAsync(invalid)).Errors);
        using (var invalid = await client.PostAsJsonAsync("/reminders", new { userId = 0, message = "", bookId = -1 }))
            Assert.NotEmpty((await AssertValidationAsync(invalid)).Errors);
        Authenticate(client, reader.Token);
        using (var invalid = await client.PostAsJsonAsync("/books/borrow", new { bookId = 0, days = -1 }))
            Assert.NotEmpty((await AssertValidationAsync(invalid)).Errors);
        await using var db = app.CreateContext();
        Assert.Equal(500, await db.Books.CountAsync());
        Assert.Equal(2, await db.Users.CountAsync());
        Assert.Empty(await db.BorrowedBooks.ToListAsync());
        Assert.Empty(await db.Reminders.ToListAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-valid-jwt")]
    public async Task MissingOrInvalidBearerToken_IsRejectedWithoutChangingDatabase(string? token)
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        if (token is not null)
            Authenticate(app.Client, token);

        using var response = await app.Client.PostAsync("/loans/123/return", null);
        var problem = await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "application/problem+json");
        Assert.Equal("Authentication required", problem.Title);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
        await using var db = app.CreateContext();
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.BorrowedBooks.CountAsync());
        Assert.Equal(500, await db.Books.CountAsync());
    }

    [Fact]
    public async Task NonexistentResources_ReturnNotFoundWithoutChangingState()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var librarian = await SetupAsync(app.Client);
        Authenticate(app.Client, librarian.Token);
        using (var missingBook = await app.Client.GetAsync("/books/2147483647"))
            await AssertProblemAsync(missingBook, HttpStatusCode.NotFound);
        using (var missingLoan = await app.Client.PostAsync("/loans/2147483647/return", null))
            await AssertProblemAsync(missingLoan, HttpStatusCode.NotFound, "application/problem+json");
        await using var db = app.CreateContext();
        Assert.Equal(500, await db.Books.CountAsync());
        Assert.Equal(0, await db.BorrowedBooks.CountAsync());
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task BooksSearchEscapesLikeWildcards_SupportsPagination_AndSwaggerIsDisabledOutsideDevelopment()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await app.StartAsync();
        var client = app.Client;

        using (var swagger = await client.GetAsync("/swagger/v1/swagger.json"))
            Assert.Equal(HttpStatusCode.NotFound, swagger.StatusCode);

        using (var unauth = await client.GetAsync("/auth/me"))
        {
            var problem = await AssertProblemAsync(unauth, HttpStatusCode.Unauthorized, "application/problem+json");
            Assert.Equal("Authentication required", problem.Title);
        }

        var librarian = await SetupAsync(client);
        Authenticate(client, librarian.Token);

        using (var createLiteral = await client.PostAsJsonAsync("/books", new { title = "100% Pure_Lambda", author = "Alonzo" }))
            await ReadAsync<BookResponse>(createLiteral, HttpStatusCode.Created);

        using (var percentSearch = await client.GetAsync("/books?search=%25"))
        {
            var matches = await ReadAsync<BookResponse[]>(percentSearch, HttpStatusCode.OK);
            var single = Assert.Single(matches);
            Assert.Equal("100% Pure_Lambda", single.Title);
        }

        using (var underscoreSearch = await client.GetAsync("/books?search=_"))
        {
            var matches = await ReadAsync<BookResponse[]>(underscoreSearch, HttpStatusCode.OK);
            Assert.Contains(matches, b => b.Title == "100% Pure_Lambda");
            Assert.True(matches.Length < 10);
        }

        using (var paged = await client.GetAsync("/books?page=1&pageSize=5"))
        {
            var page1 = await ReadAsync<BookResponse[]>(paged, HttpStatusCode.OK);
            Assert.Equal(5, page1.Length);
        }

        using (var badPage = await client.GetAsync("/books?page=0&pageSize=500"))
            Assert.NotEmpty((await AssertValidationAsync(badPage)).Errors);

        var reader = await RegisterAsync(client, "reader@example.com");
        Authenticate(client, reader.Token);
        using (var hugeDays = await client.PostAsJsonAsync("/books/borrow", new { bookId = 1, days = 366 }))
            Assert.NotEmpty((await AssertValidationAsync(hugeDays)).Errors);
    }

    private static object Account(string email) => new { fullName = "Integration User", email, password = Password };

    private static async Task<AuthResponse> SetupAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/setup") { Content = JsonContent.Create(Account("librarian@example.com")) };
        request.Headers.Add("X-Setup-Secret", HttpApplicationFixture.BootstrapSecret);
        using var response = await client.SendAsync(request);
        var result = await ReadAsync<AuthResponse>(response, HttpStatusCode.Created);
        Assert.Equal($"/users/{result.User.Id}", response.Headers.Location?.OriginalString);
        return result;
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/auth/register", Account(email));
        var result = await ReadAsync<AuthResponse>(response, HttpStatusCode.Created);
        Assert.Equal($"/users/{result.User.Id}", response.Headers.Location?.OriginalString);
        return result;
    }

    private static async Task<AuthResponse> LoginAsync(HttpClient client, string email)
    {
        using var response = await client.PostAsJsonAsync("/auth/login", new { email, password = Password });
        return await ReadAsync<AuthResponse>(response, HttpStatusCode.OK);
    }

    private static async Task<BookResponse> CreateBookAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/books", new { title = "HTTP Integration Book", author = "Test Author" });
        var result = await ReadAsync<BookResponse>(response, HttpStatusCode.Created);
        Assert.Equal($"/books/{result.Id}", response.Headers.Location?.OriginalString);
        Assert.True(result.Available);
        return result;
    }

    private static async Task<BorrowRecordResponse> BorrowAsync(HttpClient client, int bookId)
    {
        using var response = await client.PostAsJsonAsync("/books/borrow", new { bookId });
        var loan = await ReadAsync<BorrowRecordResponse>(response, HttpStatusCode.OK);
        Assert.Equal(bookId, loan.BookId);
        Assert.Null(loan.ReturnedAt);
        return loan;
    }

    private static void Authenticate(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        await AssertNoSensitiveDetailsAsync(response);
        var value = await response.Content.ReadFromJsonAsync<T>();
        Assert.NotNull(value);
        return value;
    }

    private static async Task<ProblemDetails> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string mediaType = "application/json")
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        await AssertNoSensitiveDetailsAsync(response);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal((int)status, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        return problem;
    }

    private static async Task<ValidationProblemDetails> AssertValidationAsync(HttpResponseMessage response, string mediaType = "application/json")
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        await AssertNoSensitiveDetailsAsync(response);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        return problem;
    }

    private static async Task AssertNoSensitiveDetailsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Npgsql", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(HttpApplicationFixture.BootstrapSecret, body);
    }
}
