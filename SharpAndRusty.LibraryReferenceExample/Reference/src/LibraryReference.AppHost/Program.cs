var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("library-postgres-data")
    .WithPgAdmin();

var libraryDb = postgres.AddDatabase("librarydb");

var api = builder.AddDotnetProject("api", "../LibraryReference.Api/LibraryReference.Api.csproj")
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
