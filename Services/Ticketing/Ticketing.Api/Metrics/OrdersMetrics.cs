using System.Diagnostics.Metrics;

namespace Ticketing.Api.Metrics;

/// <summary>
/// Criterion 6 & 7: Orders business metrics class.
/// Singleton registered in DI.
/// Meter named "Orders.Api" created via IMeterFactory.
/// Counter with tags and "orders." prefix.
/// Histogram for duration in ms for all executions (successful & failed).
/// ObservableGauge for current state (orders in AwaitingValidation / active).
/// Low cardinality tags only (no user IDs or request IDs).
/// </summary>
public sealed class OrdersMetrics : IDisposable
{
    public const string MeterName = "Orders.Api";

    private readonly Meter _meter;
    private readonly Counter<long> _ordersCreated;
    private readonly Counter<long> _ordersConfirmed;
    private readonly Counter<long> _ordersCancelled;
    private readonly Histogram<double> _orderDuration;

    private long _awaitingValidationCount;

    public OrdersMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _ordersCreated = _meter.CreateCounter<long>(
            "orders.created",
            unit: "{order}",
            description: "Total number of orders created");

        _ordersConfirmed = _meter.CreateCounter<long>(
            "orders.confirmed",
            unit: "{order}",
            description: "Total number of orders confirmed");

        _ordersCancelled = _meter.CreateCounter<long>(
            "orders.cancelled",
            unit: "{order}",
            description: "Total number of orders cancelled");

        _orderDuration = _meter.CreateHistogram<double>(
            "orders.duration",
            unit: "ms",
            description: "Duration of order operations in milliseconds");

        _meter.CreateObservableGauge(
            "orders.awaiting_validation",
            () => _awaitingValidationCount,
            unit: "{order}",
            description: "Current number of orders awaiting validation / pending confirmation");
    }

    public void RecordOrderCreated(string status = "Pending")
    {
        _ordersCreated.Add(1, new KeyValuePair<string, object?>("order.status", status));
        Interlocked.Increment(ref _awaitingValidationCount);
    }

    public void RecordOrderConfirmed(string status = "Confirmed")
    {
        _ordersConfirmed.Add(1, new KeyValuePair<string, object?>("order.status", status));
        if (Interlocked.Read(ref _awaitingValidationCount) > 0)
        {
            Interlocked.Decrement(ref _awaitingValidationCount);
        }
    }

    public void RecordOrderCancelled(string reason = "UserCancelled")
    {
        _ordersCancelled.Add(1, new KeyValuePair<string, object?>("order.status", "Cancelled"),
                              new KeyValuePair<string, object?>("reason", reason));
        if (Interlocked.Read(ref _awaitingValidationCount) > 0)
        {
            Interlocked.Decrement(ref _awaitingValidationCount);
        }
    }

    public void RecordDuration(double milliseconds, string operation, string result = "Success")
    {
        _orderDuration.Record(milliseconds,
            new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("result", result));
    }

    public void SetAwaitingValidationCount(long count)
    {
        Interlocked.Exchange(ref _awaitingValidationCount, count);
    }

    public void Dispose() => _meter.Dispose();
}
