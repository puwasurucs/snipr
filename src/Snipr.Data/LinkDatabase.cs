using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Snipr.Data;

public static class LinkDatabase
{
    public const string ConnectionName = "cosmos";
    public const string Name = "snipr";
    public const string Links = "links";
    public const string Idempotency = "idempotency";
    public const string Clicks = "clicks";

    public const string DurationMetric = "snipr.database.duration";
    public const string RequestUnitsMetric = "snipr.database.request_units";

    private const int NoExpiryUnlessSetOnItem = -1;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        // Cosmos DB rejects "ttl": null; the property must be absent.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ContainerProperties LinksContainer => PointReadOnly(Links, NoExpiryUnlessSetOnItem);

    public static ContainerProperties IdempotencyContainer => PointReadOnly(Idempotency, (int)TimeSpan.FromHours(24).TotalSeconds);

    // Reading statistics filters on exactly these two. Without the index, each request would read a link's whole history.
    public static ContainerProperties ClicksContainer => new(Clicks, "/code")
    {
        IndexingPolicy =
        {
            ExcludedPaths = { new ExcludedPath { Path = "/*" } },
            CompositeIndexes = { new() { new() { Path = "/code" }, new() { Path = "/day" } } },
        },
    };

    public static IHostApplicationBuilder AddLinkDatabase(this IHostApplicationBuilder builder)
    {
        builder.AddAzureCosmosClient(
            ConnectionName,
            // Every replica shares this database. If it failed readiness, an outage would remove all of them at
            // once without bringing the database back.
            settings => settings.DisableHealthChecks = true,
            (services, options) =>
            {
                options.UseSystemTextJsonSerializerWithOptions = JsonOptions;
                options.CustomHandlers.Add(new DatabaseMetrics(services.GetRequiredService<IMeterFactory>()));
            });

        return builder;
    }

    /// <summary>The status for a failed request. Being overloaded or unreachable passes, so it is not reported as a bug in the service.</summary>
    public static int StatusCodeFor(Exception exception) =>
        (int)(exception is CosmosException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout or HttpStatusCode.ServiceUnavailable }
                // The client's first connection fails with this one instead.
                or HttpRequestException
            ? HttpStatusCode.ServiceUnavailable
            : HttpStatusCode.InternalServerError);

    // Items are only ever read by ID, so indexing other properties would make each write dearer for nothing.
    private static ContainerProperties PointReadOnly(string name, int defaultTimeToLive) => new(name, "/id")
    {
        DefaultTimeToLive = defaultTimeToLive,
        IndexingPolicy = { ExcludedPaths = { new ExcludedPath { Path = "/*" } } },
    };
}
