using System.Net;
using System.Net.Http.Json;
using LibraryReference.Api.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace LibraryReference.Api.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public sealed class HttpFixtureIsolationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task HostsApplyMigrationsAndSeedSeparateDisposableDatabases()
    {
        await using var first = new HttpApplicationFixture(postgres);
        await using var second = new HttpApplicationFixture(postgres);
        await first.StartAsync();
        await second.StartAsync();

        await using var firstDb = first.CreateContext();
        await using var secondDb = second.CreateContext();
        Assert.NotEqual(firstDb.Database.GetDbConnection().Database, secondDb.Database.GetDbConnection().Database);
        Assert.NotEmpty(await firstDb.Database.GetAppliedMigrationsAsync());
        Assert.NotEmpty(await secondDb.Database.GetAppliedMigrationsAsync());
        Assert.Equal(500, await firstDb.Books.CountAsync());
        Assert.Equal(500, await secondDb.Books.CountAsync());

        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/setup")
        {
            Content = JsonContent.Create(new SetupLibrarianRequest("Test Librarian", "librarian@example.test", "password123"))
        };
        request.Headers.Add("X-Setup-Secret", HttpApplicationFixture.BootstrapSecret);
        using var response = await first.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var firstStatus = await first.Client.GetFromJsonAsync<AuthStatusResponse>("/auth/status");
        var secondStatus = await second.Client.GetFromJsonAsync<AuthStatusResponse>("/auth/status");
        Assert.NotNull(firstStatus);
        Assert.NotNull(secondStatus);
        Assert.True(firstStatus.Initialized);
        Assert.False(secondStatus.Initialized);
        Assert.Equal(1, await firstDb.Users.CountAsync());
        Assert.Equal(0, await secondDb.Users.CountAsync());
    }

    [Fact]
    public async Task FailedHostStartup_RemovesItsDisposableDatabase()
    {
        await using var app = new HttpApplicationFixture(postgres);
        await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync(invalidSigningKey: true));

        await using var containerContext = postgres.CreateContext();
        var remaining = await containerContext.Database
            .SqlQueryRaw<bool>("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = {0}) AS \"Value\"", app.DatabaseName)
            .SingleAsync();
        Assert.False(remaining);
    }
}
