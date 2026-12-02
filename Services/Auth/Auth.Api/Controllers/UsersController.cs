using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Auth.Api.Contracts;
using Auth.Api.Domain;
using Auth.Api.Persistence;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Auth.Api.Controllers;

[ApiController]
[Route("users")]
[Authorize]
public sealed class UsersController(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    ApplicationDbContext dbContext) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType<IReadOnlyList<UserResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UserResponse>>> GetAll(CancellationToken cancellationToken)
    {
        var users = await dbContext.Users
            .AsNoTracking()
            .OrderBy(u => u.UserName)
            .ToListAsync(cancellationToken);

        var roleAssignments = await (
            from userRole in dbContext.UserRoles.AsNoTracking()
            join role in dbContext.Roles.AsNoTracking() on userRole.RoleId equals role.Id
            select new { userRole.UserId, role.Name })
            .ToListAsync(cancellationToken);

        var rolesByUser = roleAssignments
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .GroupBy(x => x.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Name!).ToArray());

        var responses = users
            .Select(user => ToResponse(user, rolesByUser.TryGetValue(user.Id, out var roles) ? roles : []))
            .ToList();

        return Ok(responses);
    }

    [HttpGet("{id}")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> GetById(string id)
    {
        if (!IsOwnerOrAdmin(id))
        {
            return Forbid();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(ToResponse(user, roles));
    }

    [HttpPut("{id}")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> Update(string id, UpdateUserRequest request)
    {
        if (!IsOwnerOrAdmin(id))
        {
            return Forbid();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        if (!string.IsNullOrWhiteSpace(request.UserName) && request.UserName != user.UserName)
        {
            var existingByName = await userManager.FindByNameAsync(request.UserName);
            if (existingByName is not null && existingByName.Id != user.Id)
            {
                return Problem(
                    title: "Username already taken",
                    detail: "Another user already uses that username.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            user.UserName = request.UserName;
        }

        if (!string.IsNullOrWhiteSpace(request.Email) && request.Email != user.Email)
        {
            var existingByEmail = await userManager.FindByEmailAsync(request.Email);
            if (existingByEmail is not null && existingByEmail.Id != user.Id)
            {
                return Problem(
                    title: "Email already registered",
                    detail: "Another user already uses that email address.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            user.Email = request.Email;
            user.EmailConfirmed = false;
        }

        if (request.PhoneNumber is not null)
        {
            user.PhoneNumber = request.PhoneNumber;
        }

        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            var errors = result.Errors
                .GroupBy(e => e.Code)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
            return ValidationProblem(new ValidationProblemDetails(errors));
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(ToResponse(user, roles));
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(string id)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        await userManager.DeleteAsync(user);
        return NoContent();
    }

    [HttpGet("{id}/refresh-tokens")]
    [ProducesResponseType<IReadOnlyList<RefreshTokenInfoResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<RefreshTokenInfoResponse>>> GetRefreshTokens(
        string id,
        CancellationToken cancellationToken)
    {
        if (!IsOwnerOrAdmin(id))
        {
            return Forbid();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        var tokens = await dbContext.RefreshTokens
            .Where(t => t.UserId == id)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new RefreshTokenInfoResponse(
                t.Id,
                t.CreatedAt,
                t.ExpiresAt,
                t.RevokedAt,
                t.RevokedAt == null && t.ExpiresAt > DateTimeOffset.UtcNow,
                t.CreatedByIp))
            .ToListAsync(cancellationToken);

        return Ok(tokens);
    }

    [HttpGet("{id}/roles")]
    [ProducesResponseType<IReadOnlyList<string>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<string>>> GetRoles(string id)
    {
        if (!IsOwnerOrAdmin(id))
        {
            return Forbid();
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(roles.ToArray());
    }

    [HttpPost("{id}/roles")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AssignRole(
        string id,
        AssignRoleRequest request,
        [FromServices] IValidator<AssignRoleRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            var errors = validation.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
            return ValidationProblem(new ValidationProblemDetails(errors));
        }

        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        if (!await roleManager.RoleExistsAsync(request.Role))
        {
            return Problem(
                title: "Role not found",
                detail: $"Role '{request.Role}' does not exist.",
                statusCode: StatusCodes.Status404NotFound);
        }

        if (!await userManager.IsInRoleAsync(user, request.Role))
        {
            await userManager.AddToRoleAsync(user, request.Role);
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(new { user.Id, Roles = roles });
    }

    [HttpDelete("{id}/roles/{role}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveRole(string id, string role)
    {
        var user = await userManager.FindByIdAsync(id);
        if (user is null)
        {
            return NotFoundProblem(id);
        }

        if (await userManager.IsInRoleAsync(user, role))
        {
            await userManager.RemoveFromRoleAsync(user, role);
        }

        var roles = await userManager.GetRolesAsync(user);
        return Ok(new { user.Id, Roles = roles });
    }

    private bool IsOwnerOrAdmin(string targetUserId)
    {
        if (User.IsInRole("Admin"))
        {
            return true;
        }

        var currentUserId = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier);

        return string.Equals(currentUserId, targetUserId, StringComparison.Ordinal);
    }

    private ObjectResult NotFoundProblem(string id)
        => Problem(
            title: "User not found",
            detail: $"User with id '{id}' was not found.",
            statusCode: StatusCodes.Status404NotFound);

    private static UserResponse ToResponse(ApplicationUser user, IList<string> roles)
        => new(
            user.Id,
            user.UserName ?? string.Empty,
            user.Email ?? string.Empty,
            user.EmailConfirmed,
            user.PhoneNumber,
            user.CreatedAt,
            roles.ToArray());
}
