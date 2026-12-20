using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LibraryReference.Api.Security;

/// <summary>
/// Re-checks the account behind a cryptographically valid JWT on every request (wired to
/// <see cref="JwtBearerEvents.OnTokenValidated"/>). A JWT is stateless, so without this a token would
/// keep its permissions for its whole lifetime after the account is deactivated, deleted or changes role.
/// The check fails closed: if the account cannot be loaded, the request is rejected.
/// </summary>
public static class JwtAccountValidator
{
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(JwtAccountValidator));

        var principal = context.Principal ?? new ClaimsPrincipal();
        var identity = principal.GetCurrentUserId();
        if (identity.TryGetError(out _))
        {
            context.Fail("The token does not identify a user.");
            return;
        }

        var userId = identity.UnwrapOr(0);
        var repository = services.GetRequiredService<ILibraryRepository>();
        var found = await repository.FindUserByIdAsync(userId, context.HttpContext.RequestAborted);

        if (found.TryGetError(out var error))
        {
            logger.LogError("Unable to re-validate user {UserId} for a JWT: {Error}", userId, error.GetFullMessage());
            context.Fail("Unable to validate the account.");
            return;
        }

        if (found.UnwrapOr(new Option<User>.None()) is not Option<User>.Some(var user))
        {
            context.Fail("The account no longer exists.");
            return;
        }

        if (!user.IsActive)
        {
            context.Fail("The account has been deactivated.");
            return;
        }

        // The role claim is baked into the token; reject it if the stored role has changed since issuance.
        var tokenRole = principal.FindFirstValue(ClaimTypes.Role);
        if (!string.Equals(tokenRole, user.Role.ToString(), StringComparison.Ordinal))
        {
            context.Fail("The token's role is out of date.");
        }
    }
}
