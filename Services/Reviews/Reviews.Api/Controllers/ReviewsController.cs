using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Reviews.Application.Abstractions;
using Reviews.Application.Reviews;

namespace Reviews.Api.Controllers;

[ApiController]
[Route("api/reviews")]
[Authorize]
public sealed class ReviewsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = "reviews.read")]
    [ProducesResponseType<IReadOnlyList<ReviewDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReviewDto>>> GetList(
        [FromQuery] string? eventPublicId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
        => Ok(await sender.Send(new GetReviewsListQuery(eventPublicId, search, page, pageSize), cancellationToken));

    [HttpGet("{id}")]
    [Authorize(Policy = "reviews.read")]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReviewDto>> GetById(string id, CancellationToken cancellationToken)
        => Ok(await sender.Send(new GetReviewByIdQuery(id), cancellationToken));

    [HttpPost]
    [Authorize(Policy = "reviews.write")]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewDto>> Create(CreateReviewCommand command, CancellationToken cancellationToken)
    {
        var effectiveCommand = command;
        if (!IsElevatedUser())
        {
            var currentUserId = GetCurrentUserId();
            if (string.IsNullOrWhiteSpace(currentUserId))
            {
                return Forbid();
            }

            effectiveCommand = command with { UserPublicId = currentUserId };
        }

        var created = await sender.Send(effectiveCommand, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id}")]
    [Authorize(Policy = "reviews.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(string id, UpdateReviewBody body, CancellationToken cancellationToken)
    {
        var isElevated = IsElevatedUser();
        var currentUserId = GetCurrentUserId();
        if (!isElevated && string.IsNullOrWhiteSpace(currentUserId))
        {
            return Forbid();
        }

        await sender.Send(
            new UpdateReviewCommand(id, body.ExpectedVersion, body.Rating, body.Text, body.Photos, currentUserId, isElevated),
            cancellationToken);
        return NoContent();
    }

    [HttpDelete("{id}")]
    [Authorize(Policy = "reviews.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string id, [FromQuery] long expectedVersion, CancellationToken cancellationToken)
    {
        var isElevated = IsElevatedUser();
        var currentUserId = GetCurrentUserId();
        if (!isElevated && string.IsNullOrWhiteSpace(currentUserId))
        {
            return Forbid();
        }

        await sender.Send(new DeleteReviewCommand(id, expectedVersion, currentUserId, isElevated), cancellationToken);
        return NoContent();
    }

    private bool IsElevatedUser()
        => User.IsInRole("Admin") || User.IsInRole("Manager")
            || User.IsInRole("admin") || User.IsInRole("manager");

    private string? GetCurrentUserId()
        => User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
}

public sealed record UpdateReviewBody(long ExpectedVersion, int Rating, string Text, IReadOnlyList<string>? Photos);
