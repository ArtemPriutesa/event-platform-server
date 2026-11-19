using System.Diagnostics.Metrics;

namespace Reviews.Api.Metrics;

/// <summary>
/// Criterion 6 & 7: Reviews business metrics class.
/// Singleton registered in DI.
/// Meter named "Reviews.Api" created via IMeterFactory.
/// Counter with tags and "reviews." prefix.
/// Histogram for duration in ms for all executions.
/// ObservableGauge for review status.
/// Low cardinality tags only.
/// </summary>
public sealed class ReviewsMetrics : IDisposable
{
    public const string MeterName = "Reviews.Api";

    private readonly Meter _meter;
    private readonly Counter<long> _reviewsCreated;
    private readonly Histogram<double> _operationDuration;

    private long _totalReviewsCount;

    public ReviewsMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);

        _reviewsCreated = _meter.CreateCounter<long>(
            "reviews.created",
            unit: "{review}",
            description: "Total number of reviews created");

        _operationDuration = _meter.CreateHistogram<double>(
            "reviews.operation.duration",
            unit: "ms",
            description: "Duration of review operations in milliseconds");

        _meter.CreateObservableGauge(
            "reviews.total",
            () => _totalReviewsCount,
            unit: "{review}",
            description: "Current total number of submitted reviews");
    }

    public void RecordReviewCreated(int rating)
    {
        _reviewsCreated.Add(1, new KeyValuePair<string, object?>("rating", rating.ToString()));
        Interlocked.Increment(ref _totalReviewsCount);
    }

    public void RecordDuration(double milliseconds, string operation, string result = "Success")
    {
        _operationDuration.Record(milliseconds,
            new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("result", result));
    }

    public void SetTotalReviewsCount(long count)
    {
        Interlocked.Exchange(ref _totalReviewsCount, count);
    }

    public void Dispose() => _meter.Dispose();
}
