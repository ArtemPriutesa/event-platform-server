using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Platform.ServiceDefaults.Caching;
using Platform.ServiceDefaults.Authorization;
using Ticketing.Api.Metrics;
using Ticketing.Bll.Contracts;
using Ticketing.Bll.Services;
using Ticketing.Dal.Persistence;

namespace Ticketing.Api.Controllers;

[ApiController]
[Route("api/reservations")]
[Route("api/orders")]
[Authorize]
public sealed class ReservationsController(
    ITicketingService ticketingService,
    TicketingDbContext dbContext,
    IHybridCache cache,
    OrdersMetrics metrics) : ControllerBase
{
    [HttpGet]
    [RequirePermission("orders.read")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAll(CancellationToken cancellationToken)
    {
        var query = dbContext.Reservations
            .AsNoTracking()
            .OrderByDescending(r => r.Id);

        if (IsElevatedUser() || IsTrustedServiceClient())
        {
            var all = await query
                .Select(r => new { r.Id, r.PublicId, r.UserPublicId, r.Status, r.ExpiresAt })
                .ToListAsync(cancellationToken);
            return Ok(all);
        }

        if (!TryGetCurrentUserGuid(out var userGuid))
        {
            return Forbid();
        }

        var own = await query
            .Where(r => r.UserPublicId == userGuid)
            .Select(r => new { r.Id, r.PublicId, r.UserPublicId, r.Status, r.ExpiresAt })
            .ToListAsync(cancellationToken);
        return Ok(own);
    }

    [HttpPost]
    [RequirePermission("orders.write")]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReservationResponse>> Create(
        CreateReservationRequest request,
        [FromServices] IValidator<CreateReservationRequest> validator,
        CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var effectiveRequest = request;
            if (!IsElevatedUser())
            {
                if (!TryGetCurrentUserGuid(out var userGuid))
                {
                    return Forbid();
                }

                effectiveRequest = new CreateReservationRequest
                {
                    UserPublicId = userGuid,
                    Contact = request.Contact,
                    Items = request.Items
                };
            }

            var validation = await validator.ValidateAsync(effectiveRequest, cancellationToken);
            if (!validation.IsValid)
            {
                var errors = validation.Errors
                    .GroupBy(error => error.PropertyName)
                    .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray());
                return ValidationProblem(new ValidationProblemDetails(errors));
            }

            var created = await ticketingService.CreateReservationAsync(effectiveRequest, cancellationToken);
            await InvalidateProductsAsync(created.Items.Select(item => item.TicketTypeId), "reservation created", cancellationToken);
            metrics.RecordOrderCreated(created.Status.ToString());
            success = true;
            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }
        finally
        {
            sw.Stop();
            metrics.RecordDuration(sw.Elapsed.TotalMilliseconds, "create_order", success ? "Success" : "Failure");
        }
    }

    [HttpGet("{id:long}")]
    [RequirePermission("orders.read")]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationResponse>> GetById(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var result = await ticketingService.GetReservationAsync(id, cancellationToken);
            if (!CanAccessReservation(result.UserPublicId))
            {
                return Forbid();
            }

            success = true;
            return Ok(result);
        }
        finally
        {
            sw.Stop();
            metrics.RecordDuration(sw.Elapsed.TotalMilliseconds, "get_order_by_id", success ? "Success" : "Failure");
        }
    }

    [HttpGet("{id:long}/explicit")]
    [RequirePermission("orders.read")]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationResponse>> GetExplicit(long id, CancellationToken cancellationToken)
    {
        var result = await ticketingService.GetReservationExplicitAsync(id, cancellationToken);
        return CanAccessReservation(result.UserPublicId) ? Ok(result) : Forbid();
    }

    [HttpGet("{id:long}/ticket-types")]
    [RequirePermission("orders.read")]
    [ProducesResponseType<IReadOnlyList<TicketTypeResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TicketTypeResponse>>> GetTicketTypes(
        long id,
        CancellationToken cancellationToken)
    {
        var owner = await dbContext.Reservations
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => (Guid?)r.UserPublicId)
            .FirstOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return NotFound();
        }

        if (!CanAccessReservation(owner.Value))
        {
            return Forbid();
        }

        return Ok(await ticketingService.GetReservationTicketTypesAsync(id, cancellationToken));
    }

    [HttpPut("{id:long}")]
    [RequirePermission("orders.write")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        long id,
        UpdateReservationRequest request,
        CancellationToken cancellationToken)
    {
        var owner = await dbContext.Reservations
            .AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => (Guid?)r.UserPublicId)
            .FirstOrDefaultAsync(cancellationToken);

        if (owner is null)
        {
            return NotFound();
        }

        if (!CanAccessReservation(owner.Value))
        {
            return Forbid();
        }

        var updated = await ticketingService.UpdateReservationNoteAsync(id, request.Note, cancellationToken);
        return Ok(new { updated.Id, updated.PublicId, updated.Status });
    }

    [HttpDelete("{id:long}")]
    [RequirePermission("orders.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(long id, CancellationToken cancellationToken)
    {
        var reservation = await ticketingService.GetReservationAsync(id, cancellationToken);
        if (!CanAccessReservation(reservation.UserPublicId))
        {
            return Forbid();
        }

        if (reservation.Status == Ticketing.Domain.Entities.ReservationStatus.Held)
        {
            await ticketingService.CancelReservationAsync(id, cancellationToken);
            await InvalidateProductsAsync(reservation.Items.Select(item => item.TicketTypeId), "reservation deleted", cancellationToken);
            return NoContent();
        }

        if (reservation.Status == Ticketing.Domain.Entities.ReservationStatus.Confirmed)
        {
            return Problem(
                title: "Conflict",
                detail: "Confirmed reservations with issued tickets cannot be deleted.",
                statusCode: StatusCodes.Status409Conflict);
        }

        return NoContent();
    }

    [HttpPost("{id:long}/confirm")]
    [HttpPost("{id:long}/approve")]
    [RequirePermission("orders.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Confirm(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var reservation = await ticketingService.GetReservationAsync(id, cancellationToken);
            if (!CanAccessReservation(reservation.UserPublicId))
            {
                return Forbid();
            }

            await ticketingService.ConfirmReservationAsync(id, cancellationToken);
            await InvalidateProductsAsync(reservation.Items.Select(item => item.TicketTypeId), "reservation confirmed", cancellationToken);
            metrics.RecordOrderConfirmed("Confirmed");
            success = true;
            return NoContent();
        }
        finally
        {
            sw.Stop();
            metrics.RecordDuration(sw.Elapsed.TotalMilliseconds, "confirm_order", success ? "Success" : "Failure");
        }
    }

    [HttpPost("{id:long}/cancel")]
    [RequirePermission("orders.write")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var reservation = await ticketingService.GetReservationAsync(id, cancellationToken);
            if (!CanAccessReservation(reservation.UserPublicId))
            {
                return Forbid();
            }

            await ticketingService.CancelReservationAsync(id, cancellationToken);
            await InvalidateProductsAsync(reservation.Items.Select(item => item.TicketTypeId), "reservation cancelled", cancellationToken);
            metrics.RecordOrderCancelled("UserCancelled");
            success = true;
            return NoContent();
        }
        finally
        {
            sw.Stop();
            metrics.RecordDuration(sw.Elapsed.TotalMilliseconds, "cancel_order", success ? "Success" : "Failure");
        }
    }

    private bool CanAccessReservation(Guid ownerPublicId)
    {
        if (IsElevatedUser() || IsTrustedServiceClient())
        {
            return true;
        }

        if (!TryGetCurrentUserGuid(out var currentUserGuid))
        {
            return false;
        }

        return currentUserGuid == ownerPublicId;
    }

    private bool IsElevatedUser()
        => User.IsInRole("Admin") || User.IsInRole("Manager")
            || User.IsInRole("admin") || User.IsInRole("manager");

    private bool IsTrustedServiceClient()
    {
        var sub = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrWhiteSpace(sub))
        {
            return false;
        }

        var clientId = User.FindFirstValue("client_id") ?? User.FindFirstValue("azp");
        return string.Equals(clientId, "aggregator_service", StringComparison.Ordinal)
            || string.Equals(clientId, "aggregator-service", StringComparison.Ordinal);
    }

    private bool TryGetCurrentUserGuid(out Guid userGuid)
    {
        var sub = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(sub, out userGuid);
    }

    private Task InvalidateProductsAsync(IEnumerable<long> ticketTypeIds, string reason, CancellationToken cancellationToken)
    {
        var tasks = ticketTypeIds
            .Distinct()
            .Select(id => cache.RemoveAsync($"catalog:product:{id}", reason, cancellationToken))
            .Append(cache.RemoveAsync("catalog:products:list", reason, cancellationToken));
        return Task.WhenAll(tasks);
    }
}

public sealed record UpdateReservationRequest(string? Note);
