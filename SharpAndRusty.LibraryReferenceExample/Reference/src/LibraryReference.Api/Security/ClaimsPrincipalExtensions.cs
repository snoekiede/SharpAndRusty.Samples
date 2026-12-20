using System.Security.Claims;
using Esox.SharpAndRusty.Extensions;
using Esox.SharpAndRusty.Types;

namespace LibraryReference.Api.Security;

public static class ClaimsPrincipalExtensions
{
    public static Result<int, Error> GetCurrentUserId(this ClaimsPrincipal principal)
    {
        var raw = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub");

        if (string.IsNullOrWhiteSpace(raw))
        {
            return Result<int, Error>.Err(Error.New("Missing user identity claim", ErrorKind.PermissionDenied));
        }

        return raw.TryParse<int>()
            .MapError(_ => Error.New("Invalid user identity claim", ErrorKind.PermissionDenied));
    }
}
