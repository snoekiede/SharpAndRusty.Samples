var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("library-postgres-data")
    .WithPgAdmin();

var libraryDb = postgres.AddDatabase("librarydb");

// Secret parameter: set via AppHost user secrets (Parameters:jwt-signing-key) or the dashboard prompt; never committed.
var jwtSigningKey = builder.AddParameter("jwt-signing-key", secret: true);

var api = builder.AddDotnetProject("api", "../LibraryReference.Api/LibraryReference.Api.csproj")
    .WithEnvironment("Jwt__SigningKey", jwtSigningKey)
    .WithReference(libraryDb)
    .WaitFor(libraryDb)
    .WithExternalHttpEndpoints();

builder.AddViteApp("web", "../LibraryReference.Web")
    .WithNpm()
    .WithReference(api)
    .WaitFor(api)
    .WithEnvironment("VITE_API_BASE_URL", api.GetEndpoint("http"))
    .WithExternalHttpEndpoints();

builder.Build().Run();
