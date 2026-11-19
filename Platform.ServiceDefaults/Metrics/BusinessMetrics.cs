using System.Diagnostics.Metrics;

namespace Platform.ServiceDefaults.Metrics;

/// <summary>
/// Criterion 6: Business metrics class with counters created via IMeterFactory.
/// Criterion 7: Histograms for request duration + gauge-metrics with low cardinality.
/// </summary>
public sealed class BusinessMetrics : IDisposable
{
    public const string MeterName = "EventPlatform.BusinessMetrics";

    private readonly Meter _meter;

    // Counters
    private readonly Counter<long> _eventsCreated;
    private readonly Counter<long> _reservationsCreated;
    private readonly Counter<long> _ticketsIssued;
    private readonly Counter<long> _reviewsCreated;
    private readonly Counter<long> _reservationsConfirmed;
    private readonly Counter<long> _reservationsCancelled;

    // Histograms (low-cardinality tags only)
    private readonly Histogram<double> _requestDuration;
    private readonly Histogram<double> _dbQueryDuration;

    // Observable Gauge — in-flight reservations count (simulated)
    private long _activeReservations;

    public BusinessMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _eventsCreated = _meter.CreateCounter<long>(
            "eventplatform.events.created",
            unit: "events",
            description: "Total number of events created");

        _reservationsCreated = _meter.CreateCounter<long>(
            "eventplatform.reservations.created",
            unit: "reservations",
            description: "Total number of reservations created");

        _ticketsIssued = _meter.CreateCounter<long>(
            "eventplatform.tickets.issued",
            unit: "tickets",
            description: "Total number of tickets issued");

        _reviewsCreated = _meter.CreateCounter<long>(
            "eventplatform.reviews.created",
            unit: "reviews",
            description: "Total number of reviews created");

        _reservationsConfirmed = _meter.CreateCounter<long>(
            "eventplatform.reservations.confirmed",
            unit: "reservations",
            description: "Total number of reservations confirmed");

        _reservationsCancelled = _meter.CreateCounter<long>(
            "eventplatform.reservations.cancelled",
            unit: "reservations",
            description: "Total number of reservations cancelled");

        // Histogram: request processing duration by operation type (low-cardinality tag)
        _requestDuration = _meter.CreateHistogram<double>(
            "eventplatform.request.duration",
            unit: "ms",
            description: "Duration of business operation requests");

        // Histogram: db query duration by entity type (low-cardinality tag)
        _dbQueryDuration = _meter.CreateHistogram<double>(
            "eventplatform.db.query.duration",
            unit: "ms",
            description: "Duration of database queries");

        // Gauge: active (pending) reservations
        _meter.CreateObservableGauge(
            "eventplatform.reservations.active",
            () => _activeReservations,
            unit: "reservations",
            description: "Number of currently active (pending) reservations");
    }

    public void RecordEventCreated() => _eventsCreated.Add(1);
    public void RecordReservationCreated() { _reservationsCreated.Add(1); Interlocked.Increment(ref _activeReservations); }
    public void RecordTicketsIssued(int count) => _ticketsIssued.Add(count);
    public void RecordReviewCreated() => _reviewsCreated.Add(1);
    public void RecordReservationConfirmed() { _reservationsConfirmed.Add(1); Interlocked.Decrement(ref _activeReservations); }
    public void RecordReservationCancelled() { _reservationsCancelled.Add(1); if (_activeReservations > 0) Interlocked.Decrement(ref _activeReservations); }

    /// <summary>Record request duration with low-cardinality operation tag.</summary>
    public void RecordRequestDuration(double milliseconds, string operation) =>
        _requestDuration.Record(milliseconds, new KeyValuePair<string, object?>("operation", operation));

    /// <summary>Record db query duration with low-cardinality entity tag.</summary>
    public void RecordDbQueryDuration(double milliseconds, string entity) =>
        _dbQueryDuration.Record(milliseconds, new KeyValuePair<string, object?>("entity", entity));

    public void Dispose() => _meter.Dispose();
}
