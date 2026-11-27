using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Payments.Api.Controllers;

[ApiController]
[Route("payments")]
[Authorize]
public sealed class PaymentsController : ControllerBase
{
    private static readonly IReadOnlyList<PaymentDto> DemoPayments =
    [
        new(1, "ORD-1001", 120.00m, "USD", "Completed", DateTimeOffset.UtcNow.AddDays(-2)),
        new(2, "ORD-1002", 75.50m, "USD", "Completed", DateTimeOffset.UtcNow.AddDays(-1))
    ];

    [HttpGet]
    [Authorize(Policy = "payments.read")]
    [ProducesResponseType<IReadOnlyList<PaymentDto>>(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<PaymentDto>> GetAll()
        => Ok(DemoPayments);

    [HttpPost("process")]
    [Authorize(Policy = "payments.process")]
    [ProducesResponseType<PaymentOperationResponse>(StatusCodes.Status200OK)]
    public ActionResult<PaymentOperationResponse> Process([FromBody] ProcessPaymentRequest request)
        => Ok(new PaymentOperationResponse(
            Guid.NewGuid().ToString("N"),
            request.OrderId,
            request.Amount,
            "Processed",
            DateTimeOffset.UtcNow));

    [HttpPost("refund")]
    [Authorize(Policy = "payments.refund")]
    [ProducesResponseType<PaymentOperationResponse>(StatusCodes.Status200OK)]
    public ActionResult<PaymentOperationResponse> Refund([FromBody] RefundPaymentRequest request)
        => Ok(new PaymentOperationResponse(
            request.TransactionId,
            request.OrderId,
            request.Amount,
            "Refunded",
            DateTimeOffset.UtcNow));
}

public sealed record PaymentDto(long Id, string OrderId, decimal Amount, string Currency, string Status, DateTimeOffset CreatedAt);
public sealed record ProcessPaymentRequest(string OrderId, decimal Amount, string Currency = "USD");
public sealed record RefundPaymentRequest(string TransactionId, string OrderId, decimal Amount);
public sealed record PaymentOperationResponse(string TransactionId, string OrderId, decimal Amount, string Status, DateTimeOffset Timestamp);
