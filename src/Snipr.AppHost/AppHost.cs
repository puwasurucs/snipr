using Aspire.Hosting.Azure;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Snipr.Data;

var builder = DistributedApplication.CreateBuilder(args);

// RunAsEmulator is mandatory. Without it, Aspire creates a real Cosmos DB account with whatever Azure login it finds.
var cosmos = builder.AddAzureCosmosDB(LinkDatabase.ConnectionName).RunAsEmulator();
var database = cosmos.AddCosmosDatabase(LinkDatabase.Name);
var links = AddContainer(database, LinkDatabase.LinksContainer);
var idempotency = AddContainer(database, LinkDatabase.IdempotencyContainer);
var dailyClicks = AddContainer(database, LinkDatabase.ClicksContainer);

// Without RunAsEmulator, Aspire creates a real Event Hubs namespace with whatever Azure login it finds.
var clicks = builder.AddAzureEventHubs("eventhubs").RunAsEmulator()
    .AddHub(Click.HubName)
    .WithProperties(hub => hub.PartitionCount = Click.PartitionCount);

// Without RunAsEmulator, Aspire creates a real storage account with whatever Azure login it finds.
var storage = builder.AddAzureStorage("storage").RunAsEmulator();
var blobs = storage.AddBlobs("blobs");
var checkpoints = storage.AddBlobContainer("checkpoints");

var redirect = builder.AddDotnetProject("redirect", "../Snipr.Redirect/Snipr.Redirect.csproj")
    .WithHttpHealthCheck("/health")
    .WithReference(cosmos)
    .WithReference(clicks)
    .WaitFor(links);

var creation = builder.AddDotnetProject("links", "../Snipr.Links/Snipr.Links.csproj")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("PublicBaseUrl", redirect.GetEndpoint("http"))
    .WithReference(cosmos)
    .WaitFor(links)
    .WaitFor(idempotency)
    .WaitFor(dailyClicks);

var analytics = builder.AddDotnetProject("analytics", "../Snipr.Analytics/Snipr.Analytics.csproj")
    .WithHttpHealthCheck("/health")
    .WithReference(cosmos)
    .WithReference(clicks)
    .WithReference(blobs)
    .WaitFor(dailyClicks)
    .WaitFor(clicks)
    .WaitFor(checkpoints);

builder.AddViteApp("web", "../Snipr.Web")
    .WithEndpoint("http", endpoint => endpoint.Port = 5100)
    .WithEnvironment("LINKS_URL", creation.GetEndpoint("http"))
    .WithEnvironment("VITE_PUBLIC_BASE_URL", redirect.GetEndpoint("http"))
    .WaitFor(creation);

var prometheus = builder.AddContainer("prometheus", "prom/prometheus", "v3.17.0")
    .WithArgs(
        "--config.file=/etc/prometheus/prometheus.yml",
        "--storage.tsdb.path=/prometheus",
        "--web.enable-otlp-receiver")
    .WithHttpEndpoint(targetPort: 9090);

builder.AddContainer("grafana", "grafana/grafana", "13.4.1")
    .WithBindMount("../../observability/datasource.yaml", "/etc/grafana/provisioning/datasources/snipr.yaml", isReadOnly: true)
    .WithBindMount("../../observability/dashboards.yaml", "/etc/grafana/provisioning/dashboards/snipr.yaml", isReadOnly: true)
    .WithBindMount("../../observability/snipr.json", "/var/lib/grafana/dashboards/snipr.json", isReadOnly: true)
    .WithEnvironment("GF_DASHBOARDS_DEFAULT_HOME_DASHBOARD_PATH", "/var/lib/grafana/dashboards/snipr.json")
    .WithEnvironment("GF_AUTH_ANONYMOUS_ENABLED", "true")
    .WithEnvironment("GF_AUTH_DISABLE_LOGIN_FORM", "true")
    .WithEnvironment("GF_AUTH_BASIC_ENABLED", "false")
    .WithEnvironment("GF_ANALYTICS_REPORTING_ENABLED", "false")
    .WithEnvironment("GF_ANALYTICS_CHECK_FOR_UPDATES", "false")
    .WithEnvironment("GF_PLUGINS_PREINSTALL_DISABLED", "true")
    .WithEnvironment("PROMETHEUS_URL", prometheus.GetEndpoint("http"))
    .WithHttpEndpoint(port: 5104, targetPort: 3000);

// The Aspire dashboard keeps the logs and traces. It shows one metric at a time and cannot calculate a success rate.
foreach (var service in new[] { redirect, creation, analytics })
{
    service
        .WithEnvironment("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", ReferenceExpression.Create($"{prometheus.GetEndpoint("http")}/api/v1/otlp/v1/metrics"))
        .WithEnvironment("OTEL_EXPORTER_OTLP_METRICS_PROTOCOL", "http/protobuf");
}

if (builder.Configuration.GetValue<bool>("LoadTest"))
{
#if DEBUG
    // The Aspire CLI can start an old Debug build even when Release is asked for, which would falsify the results.
    throw new InvalidOperationException("Load tests need a Release build. See docs/load-tests.md.");
#else
    // Set on each service because Aspire overrides the inherited value with always_on, and tracing every request
    // would be measured as part of the redirect.
    foreach (var service in new[] { redirect, creation })
    {
        service.WithEnvironment("OTEL_TRACES_SAMPLER", "traceidratio").WithEnvironment("OTEL_TRACES_SAMPLER_ARG", "0.01");
    }

    creation.WithEnvironment("CreatesPerMinute", "1000000");

    // Its writes would overload the one Cosmos DB emulator. In Azure, clicks have throughput of their own.
    analytics.WithExplicitStart();
#endif
}

builder.Build().Run();

static IResourceBuilder<AzureCosmosDBContainerResource> AddContainer(
    IResourceBuilder<AzureCosmosDBDatabaseResource> database,
    ContainerProperties properties)
{
    // Resource names are unique across the app, and "links" is also a service.
    var container = database.AddContainer($"{properties.Id}-container", properties.PartitionKeyPath, properties.Id);
    container.Resource.ContainerProperties.DefaultTimeToLive = properties.DefaultTimeToLive;
    container.Resource.ContainerProperties.IndexingPolicy = properties.IndexingPolicy;
    return container;
}
