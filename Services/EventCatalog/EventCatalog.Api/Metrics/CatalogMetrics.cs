using System.Diagnostics.Metrics;

namespace EventCatalog.Api.Metrics;

/// <summary>
/// Criterion 6 & 7: Catalog business metrics class.
/// Singleton registered in DI.
/// Meter named "Catalog.Api" created via IMeterFactory.
/// Counter with tags and "catalog." prefix.
/// Histogram for duration in ms for all executions.
/// ObservableGauge for current active events.
/// Low cardinality tags only.
/// </summary>
public sealed class CatalogMetrics : IDisposable
{
    public const string MeterName = "Catalog.Api";

    private readonly Meter _meter;
    private readonly Counter<long> _eventsCreated;
    private readonly Counter<long> _eventsPublished;
    private readonly Histogram<double> _operationDuration;

    private long _activeEventsCount;

    public CatalogMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _eventsCreated = _meter.CreateCounter<long>(
            "catalog.events.created",
            unit: "{event}",
            description: "Total number of events created in catalog");

        _eventsPublished = _meter.CreateCounter<long>(
            "catalog.events.published",
            unit: "{event}",
            description: "Total number of events published");

        _operationDuration = _meter.CreateHistogram<double>(
            "catalog.operation.duration",
            unit: "ms",
            description: "Duration of catalog operations in milliseconds");

        _meter.CreateObservableGauge(
            "catalog.events.active",
            () => _activeEventsCount,
            unit: "{event}",
            description: "Current number of active catalog events");
    }

    public void RecordEventCreated(string category = "General")
    {
        _eventsCreated.Add(1, new KeyValuePair<string, object?>("category", category));
        Interlocked.Increment(ref _activeEventsCount);
    }

    public void RecordEventPublished(string status = "Published")
    {
        _eventsPublished.Add(1, new KeyValuePair<string, object?>("status", status));
    }

    public void RecordDuration(double milliseconds, string operation, string result = "Success")
    {
        _operationDuration.Record(milliseconds,
            new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("result", result));
    }

    public void SetActiveEventsCount(long count)
    {
        Interlocked.Exchange(ref _activeEventsCount, count);
    }

    public void Dispose() => _meter.Dispose();
}
