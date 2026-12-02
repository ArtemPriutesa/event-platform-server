using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Platform.ServiceDefaults.Authorization;

namespace Payments.Api.Controllers;

[ApiController]
[Route("payments")]
[Authorize]
public sealed partial class PaymentsController : ControllerBase
{
    private static readonly IReadOnlyList<PaymentDto> DemoPayments =
    [
        new(1, "ORD-1001", 120.00m, "USD", "Completed", DateTimeOffset.UtcNow.AddDays(-2)),
        new(2, "ORD-1002", 75.50m, "USD", "Completed", DateTimeOffset.UtcNow.AddDays(-1))
    ];

    private static readonly ConcurrentDictionary<string, PaymentOperationResponse> IdempotencyStore = new(StringComparer.Ordinal);

    [HttpGet]
    [Authorize(Roles = "Admin,admin,Manager,manager")]
    [RequirePermission("payments.read")]
    [ProducesResponseType<IReadOnlyList<PaymentDto>>(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<PaymentDto>> GetAll()
        => Ok(DemoPayments);

    [HttpPost("process")]
    [RequirePermission("payments.process")]
    [ProducesResponseType<PaymentOperationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public ActionResult<PaymentOperationResponse> Process(
        [FromBody] ProcessPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null)
    {
        if (string.IsNullOrWhiteSpace(request.OrderId)
            || request.Amount <= 0
            || string.IsNullOrWhiteSpace(request.Currency)
            || !CurrencyRegex().IsMatch(request.Currency.Trim()))
        {
            return Problem(
                title: "Validation failed",
                detail: "OrderId must be non-empty, Amount must be positive, and Currency must be a 3-letter ISO code.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? $"process:{request.OrderId.Trim()}"
            : $"process:{idempotencyKey.Trim()}";

        var response = IdempotencyStore.GetOrAdd(normalizedKey, _ => new PaymentOperationResponse(
            Guid.NewGuid().ToString("N"),
            request.OrderId.Trim(),
            request.Amount,
            "Processed",
            DateTimeOffset.UtcNow));

        return Ok(response);
    }

    [HttpPost("refund")]
    [RequirePermission("payments.refund")]
    [ProducesResponseType<PaymentOperationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public ActionResult<PaymentOperationResponse> Refund(
        [FromBody] RefundPaymentRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null)
    {
        if (string.IsNullOrWhiteSpace(request.TransactionId)
            || string.IsNullOrWhiteSpace(request.OrderId)
            || request.Amount <= 0)
        {
            return Problem(
                title: "Validation failed",
                detail: "TransactionId and OrderId must be non-empty and Amount must be positive.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var normalizedKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? $"refund:{request.TransactionId.Trim()}"
            : $"refund:{idempotencyKey.Trim()}";

        var response = IdempotencyStore.GetOrAdd(normalizedKey, _ => new PaymentOperationResponse(
            request.TransactionId.Trim(),
            request.OrderId.Trim(),
            request.Amount,
            "Refunded",
            DateTimeOffset.UtcNow));

        return Ok(response);
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyRegex();
}

public sealed record PaymentDto(long Id, string OrderId, decimal Amount, string Currency, string Status, DateTimeOffset CreatedAt);

public sealed record ProcessPaymentRequest(
    [Required] string OrderId,
    [Range(0.01, double.MaxValue)] decimal Amount,
    [Required] string Currency = "USD");

public sealed record RefundPaymentRequest(
    [Required] string TransactionId,
    [Required] string OrderId,
    [Range(0.01, double.MaxValue)] decimal Amount);

public sealed record PaymentOperationResponse(string TransactionId, string OrderId, decimal Amount, string Status, DateTimeOffset Timestamp);
