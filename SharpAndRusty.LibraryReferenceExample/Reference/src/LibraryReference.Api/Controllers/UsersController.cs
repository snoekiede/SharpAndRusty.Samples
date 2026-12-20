using Esox.SharpAndRusty.AspNetCore;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using LibraryReference.Api.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Controllers;

/// <summary>
/// User &amp; librarian management and borrowing history endpoints.
/// </summary>
[ApiController]
[Route("users")]
[Authorize]
[Produces("application/json")]
public sealed class UsersController(IUserService userService) : ControllerBase
{
    /// <summary>List all non-deleted users (Librarian only).</summary>
    [HttpGet]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(IReadOnlyList<UserResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListUsers(CancellationToken ct)
    {
        var result = await userService.ListUsersAsync(ct);
        return result.ToActionResult();
    }

    /// <summary>Get a single user by ID (Librarian only).</summary>
    [HttpGet("{id:int}")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUserById(int id, CancellationToken ct)
    {
        var result = await userService.GetUserByIdAsync(id, ct);
        return result.ToActionResult();
    }

    /// <summary>Add a new librarian account (Librarian only).</summary>
    [HttpPost("librarians")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateLibrarian([FromBody] CreateLibrarianRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateNewAccount(request.FullName, request.Email, request.Password);
        return await validation.Match(
            async data => (await userService.CreateLibrarianAsync(data.FullName, data.Email, data.Password, ct))
                .ToCreatedResult(user => $"/users/{user.Id}"),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Update a user's full name and email (Librarian only).</summary>
    [HttpPut("{id:int}")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserRequest request, CancellationToken ct)
    {
        var validation = RequestValidators.ValidateUserProfile(request.FullName, request.Email);
        return await validation.Match(
            async data => (await userService.UpdateUserAsync(id, data.FullName, data.Email, ct))
                .ToActionResult(),
            _ => Task.FromResult(validation.ToActionResult()));
    }

    /// <summary>Deactivate a user account (Librarian only; cannot deactivate self or last active librarian).</summary>
    [HttpPost("{id:int}/deactivate")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeactivateUser(int id, CancellationToken ct)
    {
        var actingIdResult = User.GetCurrentUserId();
        return await actingIdResult.Match(
            async actingId => (await userService.SetActiveStatusAsync(id, actingId, false, ct)).ToActionResult(),
            _ => Task.FromResult(actingIdResult.ToActionResult()));
    }

    /// <summary>Activate a previously deactivated user account (Librarian only).</summary>
    [HttpPost("{id:int}/activate")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(UserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ActivateUser(int id, CancellationToken ct)
    {
        var actingIdResult = User.GetCurrentUserId();
        return await actingIdResult.Match(
            async actingId => (await userService.SetActiveStatusAsync(id, actingId, true, ct)).ToActionResult(),
            _ => Task.FromResult(actingIdResult.ToActionResult()));
    }

    /// <summary>
    /// Soft-delete a user or librarian (Librarian only; cannot delete self, at least one librarian must remain, and
    /// a user with outstanding loans is rejected with 409 until each loan is returned).
    /// </summary>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteUser(int id, CancellationToken ct)
    {
        var actingIdResult = User.GetCurrentUserId();
        return await actingIdResult.Match(
            async actingId => (await userService.DeleteUserAsync(id, actingId, ct)).ToNoContentResult(),
            _ => Task.FromResult(actingIdResult.ToActionResult()));
    }

    /// <summary>Get the complete borrowing history for a specific user (Librarian only).</summary>
    [HttpGet("{id:int}/history")]
    [Authorize(Roles = "Librarian")]
    [ProducesResponseType(typeof(IReadOnlyList<HistoryRowResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetBorrowHistory(int id, CancellationToken ct)
    {
        var result = await userService.GetBorrowHistoryAsync(id, ct);
        return result.ToActionResult();
    }

    /// <summary>Get the complete borrowing history for the currently logged-in user.</summary>
    [HttpGet("me/history")]
    [ProducesResponseType(typeof(IReadOnlyList<HistoryRowResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyBorrowHistory(CancellationToken ct)
    {
        var userIdResult = User.GetCurrentUserId();
        return await userIdResult.Match(
            async userId => (await userService.GetBorrowHistoryAsync(userId, ct)).ToActionResult(),
            _ => Task.FromResult(userIdResult.ToActionResult()));
    }
}
