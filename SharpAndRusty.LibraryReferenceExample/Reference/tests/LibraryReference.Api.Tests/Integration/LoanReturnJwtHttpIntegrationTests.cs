using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class LoanReturnJwtHttpIntegrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string SigningKey = "test-only-key-for-integration-tests-1234567890";
    public Task InitializeAsync() => postgres.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ProductionJwtMiddleware_ProducesLoanProblemDetailsAndEnforcesRoles()
    {
        User reader, otherReader, librarian, otherRole;
        int loanId, bookId;
        string connectionString;
        await using (var seed = postgres.CreateContext())
        {
            reader = new User { FullName = "Reader", Email = "reader@example.com", PasswordHash = "hash", Role = UserRole.Reader };
            otherReader = new User { FullName = "Other reader", Email = "other-reader@example.com", PasswordHash = "hash", Role = UserRole.Reader };
            librarian = new User { FullName = "Librarian", Email = "librarian@example.com", PasswordHash = "hash", Role = UserRole.Librarian };
            otherRole = new User { FullName = "Other", Email = "other@example.com", PasswordHash = "hash", Role = (UserRole)2 };
            var book = new Book { Title = "Book", Author = "Author", Available = true };
            seed.AddRange(reader, otherReader, librarian, otherRole, book);
            await seed.SaveChangesAsync();
            var borrowed = await new EfLibraryRepository(seed, TimeProvider.System).BorrowBookAsync(book.Id, reader.Id, 14);
            Assert.True(borrowed.TryGetValue(out var loan));
            loanId = loan.Id;
            bookId = book.Id;
            connectionString = Assert.IsType<string>(seed.Database.GetConnectionString());
        }

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var output = new StringBuilder();
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        start.ArgumentList.Add(typeof(LoansController).Assembly.Location);
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__librarydb"] = connectionString;
        start.Environment["Jwt__SigningKey"] = SigningKey;
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.AppendLine(e.Data); };
        Assert.True(process.Start());
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            HttpResponseMessage? challenge = null;
            while (!timeout.IsCancellationRequested && !process.HasExited)
            {
                try
                {
                    challenge = await client.PostAsync("/loans/123/return", null, timeout.Token);
                    break;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(200, timeout.Token);
                }
            }
            Assert.True(challenge is not null, $"API failed to start. {output}");
            using (challenge)
            {
                await AssertProblemAsync(challenge, HttpStatusCode.Unauthorized, "Authentication required");
                Assert.Contains(challenge.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
            }

            using var swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
            var responses = swagger.RootElement.GetProperty("paths").GetProperty("/loans/{loanId}/return")
                .GetProperty("post").GetProperty("responses");
            foreach (var status in new[] { "200", "400", "401", "403", "404", "409" })
                Assert.True(responses.TryGetProperty(status, out _), $"Missing OpenAPI response {status}");

            var tokens = new JwtTokenService(Options.Create(new JwtOptions { SigningKey = SigningKey }), TimeProvider.System);
            foreach (var allowed in new[] { reader, librarian })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/loans/123/return");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateToken(allowed));
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Contains("Loan not found", await response.Content.ReadAsStringAsync());
            }

            using var forbiddenRequest = new HttpRequestMessage(HttpMethod.Post, "/loans/123/return");
            forbiddenRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateToken(otherRole));
            using var forbidden = await client.SendAsync(forbiddenRequest);
            await AssertProblemAsync(forbidden, HttpStatusCode.Forbidden, "Access forbidden");

            using var otherRequest = new HttpRequestMessage(HttpMethod.Post, $"/loans/{loanId}/return?isLibrarian=true&actingUserId={reader.Id}");
            otherRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateToken(otherReader));
            using var otherResponse = await client.SendAsync(otherRequest);
            Assert.Equal(HttpStatusCode.NotFound, otherResponse.StatusCode);

            using var returnRequest = new HttpRequestMessage(HttpMethod.Post, $"/loans/{loanId}/return");
            returnRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateToken(reader));
            using var returnResponse = await client.SendAsync(returnRequest);
            Assert.Equal(HttpStatusCode.OK, returnResponse.StatusCode);

            using var retryRequest = new HttpRequestMessage(HttpMethod.Post, $"/loans/{loanId}/return");
            retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GenerateToken(librarian));
            using var retryResponse = await client.SendAsync(retryRequest);
            Assert.Equal(HttpStatusCode.Conflict, retryResponse.StatusCode);
            Assert.Equal("application/problem+json", retryResponse.Content.Headers.ContentType?.MediaType);

            await using var verify = postgres.CreateContext();
            var returned = await verify.BorrowedBooks.AsNoTracking().SingleAsync(loan => loan.Id == loanId);
            Assert.NotNull(returned.ReturnedAt);
            Assert.Equal(reader.Id, returned.ReturnedByUserId);
            Assert.True((await verify.Books.AsNoTracking().SingleAsync(book => book.Id == bookId)).Available);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string title)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal((int)status, problem.Status);
        Assert.Equal(title, problem.Title);
    }
}
