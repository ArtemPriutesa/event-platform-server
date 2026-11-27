using Ticketing.Bll.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Ticketing.Api.Controllers;

[ApiController]
[Route("api/tickets")]
[Authorize]
public sealed class TicketsController(ITicketingService ticketingService) : ControllerBase
{
    [HttpPost("{publicId:guid}/use")]
    [Authorize(Policy = "orders.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Use(Guid publicId, CancellationToken cancellationToken)
    {
        await ticketingService.UseTicketAsync(publicId, cancellationToken);
        return NoContent();
    }
}
