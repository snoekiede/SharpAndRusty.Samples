using Esox.SharpAndRusty.AspNetCore;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Controllers;

/// <summary>
/// Authentication, initial librarian setup, and reader registration endpoints.
/// </summary>
[ApiController]
[Route("auth")]
[Produces("application/json")]
public sealed class AuthController(IAuthService authService) : ControllerBase
{
    /// <summary>Check whether an initial librarian has been created.</summary>
    [HttpGet("status")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthStatusResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatus(CancellationToken ct)
    {
        var result = await authService.GetStatusAsync(ct);
        return result.ToActionResult();
    }

    /// <summary>Create the initial librarian account on first application startup.</summary>
    [HttpPost("setup")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetupInitialLibrarian(
        [FromBody] SetupLibrarianRequest request,
        [FromHeader(Name = SetupOptions.SecretHeaderName)] string? setupSecret,
        CancellationToken ct)
    {
        var validation = RequestValidators.ValidateNewAccount(request.FullName, request.Email, request.Password);
        return await validation.Match(
            async data =>
            {
                var setupResult = await authService.SetupInitialLibrarianAsync(
                    data.FullName, data.Email, data.Password, setupSecret, ct);
                return ToAuthActionResult(
                    setupResult,
                    unauthorizedReason: "invalid_setup_secret",
                    onSuccess: auth => Created($"/users/{auth.User.Id}", auth),
                    onOtherFailure: () => setupResult.ToCreatedResult(a => $"/users/{a.User.Id}"));
            },
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Register a new reader account.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterReader([FromBody] RegisterReaderRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateNewAccount(request.FullName, request.Email, request.Password);
        return await validation.Match(
            async data => (await authService.RegisterReaderAsync(data.FullName, data.Email, data.Password, ct))
                .ToCreatedResult(auth => $"/users/{auth.User.Id}"),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Sign in with email and password (verified against a salted password hash).</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateLogin(request.Email, request.Password);
        return await validation.Match(
            async data =>
            {
                var loginResult = await authService.LoginAsync(data.Email, data.Password, ct);
                return ToAuthActionResult(
                    loginResult,
                    unauthorizedReason: "invalid_credentials",
                    onSuccess: auth => Ok(auth),
                    onOtherFailure: () => loginResult.ToActionResult());
            },
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Get the currently authenticated user's profile.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMe(CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        return await userIdResult.Match(
            async userId => (await authService.GetCurrentUserAsync(userId, ct)).ToActionResult(),
            _ => Task.FromResult(userIdResult.ToActionResult()));
    }

    private IActionResult ToAuthActionResult(
        Result<AuthResponse, Error> result,
        string unauthorizedReason,
        Func<AuthResponse, IActionResult> onSuccess,
        Func<IActionResult> onOtherFailure) =>
        result.Match(
            success: onSuccess,
            failure: err => err.TryGetMetadata("reason", out var reason) && Equals(reason, unauthorizedReason)
                ? Unauthorized(new ProblemDetails
                {
                    Title = "Unauthorized",
                    Status = StatusCodes.Status401Unauthorized,
                    Detail = err.Message
                })
                : onOtherFailure());
}
