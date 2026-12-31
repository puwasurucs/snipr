using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Azure.Cosmos;

namespace Snipr.Data;

/// <summary>Measures every call to the database. The client has metrics of its own, but only in its preview package.</summary>
internal sealed class DatabaseMetrics : RequestHandler
{
    private readonly Histogram<double> _duration;
    private readonly Counter<double> _requestUnits;

    public DatabaseMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("Snipr.Data");
        _requestUnits = meter.CreateCounter<double>(LinkDatabase.RequestUnitsMetric);
        _duration = meter.CreateHistogram(
            LinkDatabase.DurationMetric,
            unit: "s",
            // The default boundaries are meant for milliseconds.
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = [0.002, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10] });
    }

    public override async Task<ResponseMessage> SendAsync(RequestMessage request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var tags = new TagList { { "container", ContainerOf(request.RequestUri) }, { "method", request.Method.Method } };
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            _requestUnits.Add(response.Headers.RequestCharge, tags);
            tags.Add("status", (int)response.StatusCode);
            return response;
        }
        catch
        {
            tags.Add("status", "no_answer");
            throw;
        }
        finally
        {
            _duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
        }
    }

    // The rest of the path holds the short code, which would create a time series per link.
    private static string ContainerOf(Uri uri) => uri.OriginalString.Trim('/').Split('/') is ["dbs", _, "colls", var container, ..] ? container : "none";
}
