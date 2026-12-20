using LibraryReference.Api.Data.Entities;

namespace LibraryReference.Api.Security;

public interface IJwtTokenService
{
    string GenerateToken(User user);
}
