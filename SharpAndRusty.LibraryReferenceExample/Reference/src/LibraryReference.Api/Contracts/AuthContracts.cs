namespace LibraryReference.Api.Contracts;

public sealed record AuthStatusResponse(bool Initialized);

public sealed record SetupLibrarianRequest(
    string FullName,
    string Email,
    string Password);

public sealed record RegisterReaderRequest(
    string FullName,
    string Email,
    string Password);

public sealed record LoginRequest(
    string Email,
    string Password);

public sealed record AuthResponse(
    string Token,
    UserResponse User);
