using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Hosting;

namespace Snipr.Data;

public static class LinkDatabase
{
    public const string ConnectionName = "cosmos";
    public const string Name = "snipr";
    public const string Links = "links";
    public const string Idempotency = "idempotency";

    private const int NoExpiryUnlessSetOnItem = -1;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        // Cosmos DB rejects "ttl": null; the property must be absent.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ContainerProperties LinksContainer => PointReadOnly(Links, NoExpiryUnlessSetOnItem);

    public static ContainerProperties IdempotencyContainer => PointReadOnly(Idempotency, (int)TimeSpan.FromHours(24).TotalSeconds);

    public static IHostApplicationBuilder AddLinkDatabase(this IHostApplicationBuilder builder)
    {
        builder.AddAzureCosmosClient(
            ConnectionName,
            // Every replica shares this database. If it failed readiness, an outage would remove all of them at
            // once, including replicas that can still answer from cache.
            settings => settings.DisableHealthChecks = true,
            (_, options) => options.UseSystemTextJsonSerializerWithOptions = JsonOptions);

        return builder;
    }

    // Items are only ever read by ID, so indexing other properties would make each write dearer for nothing.
    private static ContainerProperties PointReadOnly(string name, int defaultTimeToLive) => new(name, "/id")
    {
        DefaultTimeToLive = defaultTimeToLive,
        IndexingPolicy = { ExcludedPaths = { new ExcludedPath { Path = "/*" } } },
    };
}
