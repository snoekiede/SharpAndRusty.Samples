using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Contracts;

public sealed record CreateLibrarianRequest(
    string FullName,
    string Email,
    string Password);

public sealed record UpdateUserRequest(
    string FullName,
    string Email);

public sealed record UserResponse(
    int Id,
    string FullName,
    string Email,
    string Role,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static UserResponse FromEntity(User user) => new(
        user.Id,
        user.FullName,
        user.Email,
        user.Role.ToString(),
        user.IsActive,
        user.CreatedAt,
        user.UpdatedAt);
}
