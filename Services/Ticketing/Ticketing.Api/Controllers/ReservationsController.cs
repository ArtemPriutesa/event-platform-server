using FluentValidation;
using Ticketing.Bll.Contracts;
using Ticketing.Bll.Services;
using Microsoft.AspNetCore.Mvc;
using Platform.ServiceDefaults.Caching;
using Ticketing.Api.Metrics;

namespace Ticketing.Api.Controllers;

[ApiController]
[Route("api/reservations")]
public sealed class ReservationsController(ITicketingService ticketingService, IHybridCache cache, OrdersMetrics metrics) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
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
            var validation = await validator.ValidateAsync(request, cancellationToken);
            if (!validation.IsValid)
            {
                var errors = validation.Errors
                    .GroupBy(error => error.PropertyName)
                    .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray());
                return ValidationProblem(new ValidationProblemDetails(errors));
            }

            var created = await ticketingService.CreateReservationAsync(request, cancellationToken);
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
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationResponse>> GetById(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var result = await ticketingService.GetReservationAsync(id, cancellationToken);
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
    [ProducesResponseType<ReservationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationResponse>> GetExplicit(long id, CancellationToken cancellationToken)
        => Ok(await ticketingService.GetReservationExplicitAsync(id, cancellationToken));

    [HttpGet("{id:long}/ticket-types")]
    [ProducesResponseType<IReadOnlyList<TicketTypeResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TicketTypeResponse>>> GetTicketTypes(
        long id,
        CancellationToken cancellationToken)
        => Ok(await ticketingService.GetReservationTicketTypesAsync(id, cancellationToken));

    [HttpPost("{id:long}/confirm")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Confirm(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var reservation = await ticketingService.GetReservationAsync(id, cancellationToken);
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
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(long id, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var success = false;
        try
        {
            var reservation = await ticketingService.GetReservationAsync(id, cancellationToken);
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

    private async Task InvalidateProductsAsync(IEnumerable<long> ticketTypeIds, string reason, CancellationToken cancellationToken)
    {
        foreach (var id in ticketTypeIds.Distinct())
            await cache.RemoveAsync($"catalog:product:{id}", reason, cancellationToken);
    }
}
