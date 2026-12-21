using Esox.SharpAndRusty.AspNetCore;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Security;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryReference.Api.Controllers;

/// <summary>Returns a specific loan as its reader or as a librarian.</summary>
[ApiController]
[Route("loans")]
[Authorize(Roles = "Reader,Librarian")]
public sealed class LoansController(IBookService bookService) : ControllerBase
{
    /// <summary>Record the return of a specific loan.</summary>
    /// <remarks>Readers may return their own loans. Librarians may return any reader's loan, including for deactivated readers.</remarks>
    /// <param name="loanId">The positive ID of the borrowing transaction to return.</param>
    /// <param name="ct">Request cancellation token.</param>
    [HttpPost("{loanId}/return")]
    [Tags("Borrowing")]
    [ProducesResponseType(typeof(ReturnRecordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReturnLoan(int loanId, CancellationToken ct)
    {
        var identity = User.GetCurrentUserId();
        if (!identity.TryGetValue(out var userId))
        {
            return identity.ToActionResult();
        }

        var result = await bookService.ReturnLoanAsync(loanId, userId, User.IsInRole("Librarian"), ct);
        return result.ToActionResult();
    }
}
