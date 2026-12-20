using System.Security.Claims;
using Esox.SharpAndRusty.Types;
using LibraryReference.Api.Contracts;
using LibraryReference.Api.Controllers;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Data.Repositories;
using LibraryReference.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class UsersControllerTests
{
    private readonly Mock<ILibraryRepository> _repo = new();
    private readonly Mock<IPasswordHasher<User>> _hasher = new();
    private readonly UsersController _controller;

    public UsersControllerTests()
    {
        var service = new UserService(_repo.Object, _hasher.Object, NullLogger<UserService>.Instance);
        _controller = new UsersController(service);

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Role, "Librarian")
        ], "TestAuth");

        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
    }

    [Fact]
    public async Task CreateLibrarian_HashesPasswordAndReturns201()
    {
        var now = DateTimeOffset.UtcNow;
        _hasher.Setup(h => h.HashPassword(It.IsAny<User>(), "Secret123")).Returns("HASHED");
        _repo.Setup(r => r.CreateUserAsync("Lib Two", "lib2@example.com", "HASHED", UserRole.Librarian, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<User, Error>.Ok(new User
            {
                Id = 2,
                FullName = "Lib Two",
                Email = "lib2@example.com",
                Role = UserRole.Librarian,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            }));

        var result = await _controller.CreateLibrarian(
            new CreateLibrarianRequest("Lib Two", "lib2@example.com", "Secret123"),
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(result);
        var user = Assert.IsType<UserResponse>(created.Value);
        Assert.Equal("Librarian", user.Role);
    }

    [Fact]
    public async Task DeleteUser_WhenDeletingSelf_Returns400()
    {
        _repo.Setup(r => r.SoftDeleteUserAsync(1, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<int>, Error>.Err(
                Error.New("You cannot delete your own account", ErrorKind.InvalidOperation)));

        var result = await _controller.DeleteUser(1, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, obj.StatusCode);
    }

    [Fact]
    public async Task DeleteUser_WhenLastLibrarian_Returns409Conflict()
    {
        _repo.Setup(r => r.SoftDeleteUserAsync(2, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<int>, Error>.Err(
                Error.New("At least one active librarian must remain", ErrorKind.AlreadyExists)));

        var result = await _controller.DeleteUser(2, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, obj.StatusCode);
    }

    [Fact]
    public async Task DeleteUser_WhenUserHasOutstandingLoans_Returns409Conflict()
    {
        _repo.Setup(r => r.SoftDeleteUserAsync(3, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<int>, Error>.Err(
                Error.New("Cannot delete a user with 1 outstanding loan(s); record the return of each borrowed book first", ErrorKind.AlreadyExists)));

        var result = await _controller.DeleteUser(3, CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, obj.StatusCode);
    }

    [Fact]
    public async Task DeactivateAndActivateUser_ReturnsUpdatedUser()
    {
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.SetUserActiveStatusAsync(3, 1, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Option<User>, Error>.Ok(new Option<User>.Some(new User
            {
                Id = 3,
                FullName = "Reader",
                Email = "reader@example.com",
                Role = UserRole.Reader,
                IsActive = false,
                CreatedAt = now,
                UpdatedAt = now
            })));

        var result = await _controller.DeactivateUser(3, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var user = Assert.IsType<UserResponse>(ok.Value);
        Assert.False(user.IsActive);
    }

    [Fact]
    public async Task GetBorrowHistory_PreservesNullableReturnedAtDistinction()
    {
        var now = DateTimeOffset.UtcNow;
        _repo.Setup(r => r.GetUserBorrowHistoryAsync(3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<IReadOnlyList<BorrowedBookRow>, Error>.Ok(
            [
                new BorrowedBookRow(1, 1, 3, now, now.AddDays(14), null, "Active Book", "Author 1"),
                new BorrowedBookRow(2, 2, 3, now.AddDays(-30), now.AddDays(-16), now.AddDays(-10), "Returned Book", "Author 2")
            ]));

        var actionResult = await _controller.GetBorrowHistory(3, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var history = Assert.IsAssignableFrom<IReadOnlyList<HistoryRowResponse>>(ok.Value);
        Assert.Equal(2, history.Count);
        Assert.Null(history[0].ReturnedAt);
        Assert.NotNull(history[1].ReturnedAt);
    }
}
