using Azure.Storage.Blobs;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Snipr.Analytics;
using Snipr.Data;
using Snipr.Links;
using Snipr.Redirect;
using Snipr.Tests;
using Testcontainers.Azurite;
using Testcontainers.EventHubs;
using Xunit;

[assembly: AssemblyFixture(typeof(SniprFixture))]

namespace Snipr.Tests;

public sealed class SniprFixture : IAsyncLifetime
{
    private const string EmulatorImage = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-EN20261123";
    private const string EventHubsImage = "mcr.microsoft.com/azure-messaging/eventhubs-emulator:2.2.1";
    private const string AzuriteImage = "mcr.microsoft.com/azure-storage/azurite:3.37.0";
    private const int GatewayPort = 8081;
    private const int HealthPort = 8080;

    // The emulator's published key. It is the same for everyone and protects nothing.
    private const string EmulatorKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";

    // The worker reads its own consumer group exclusively, which would shut out a test reading the same one.
    public const string TestConsumerGroup = "tests";

    // Tests share the stream, so those that read it have to skip this one.
    public const string UnreadableEvent = "not json";

    public const string UnreachableEventHubs =
        "Endpoint=sb://localhost:1;SharedAccessKeyName=none;SharedAccessKey=none;UseDevelopmentEmulator=true;EntityPath=clicks";

    private readonly IContainer _emulator = new ContainerBuilder(EmulatorImage)
        .WithEnvironment("PROTOCOL", "https")
        .WithEnvironment("ENABLE_EXPLORER", "false")
        .WithEnvironment("ENABLE_TELEMETRY", "false")
        .WithPortBinding(GatewayPort, assignRandomHostPort: true)
        .WithPortBinding(HealthPort, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(HealthPort).ForPath("/ready")))
        .Build();

    private readonly INetwork _network = new NetworkBuilder().Build();
    private readonly AzuriteContainer _azurite;

    // One partition keeps clicks in order, so a test can tell that an earlier request was not counted.
    private readonly EventHubsContainer _eventHubs;

    private WebApplicationFactory<LinkCreator> _links = null!;
    private WebApplicationFactory<ClickPublisher> _redirect = null!;

    public SniprFixture()
    {
        // The Event Hubs emulator needs Azurite anyway, so the worker's checkpoints share it.
        _azurite = new AzuriteBuilder(AzuriteImage).WithNetwork(_network).WithNetworkAliases("azurite").Build();
        _eventHubs = new EventHubsBuilder(EventHubsImage)
            .WithAcceptLicenseAgreement(true)
            .WithAzuriteContainer(_network, _azurite, "azurite")
            .WithConfigurationBuilder(EventHubsServiceConfiguration.Create().WithEntity(Click.HubName, 1, TestConsumerGroup))
            .Build();
    }

    public HttpClient Links { get; private set; } = null!;

    public HttpClient Redirect { get; private set; } = null!;

    public CosmosClient Cosmos { get; private set; } = null!;

    public string EventHubs => $"{_eventHubs.GetConnectionString()};EntityPath={Click.HubName}";

    public string Blobs => _azurite.GetConnectionString();

    public Container LinksContainer => Cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Links);

    public string CosmosConnectionString =>
        $"AccountEndpoint=https://{_emulator.Hostname}:{_emulator.GetMappedPublicPort(GatewayPort)}/;AccountKey={EmulatorKey};DisableServerCertificateValidation=True";

    public Container ClicksContainer => Cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Clicks);

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_emulator.StartAsync(), _eventHubs.StartAsync());

        _links = CreateLinksService();
        _redirect = CreateRedirectService(EventHubs);
        Links = _links.CreateClient();
        Redirect = _redirect.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Cosmos = _links.Services.GetRequiredService<CosmosClient>();
        Database database = await Cosmos.CreateDatabaseIfNotExistsAsync(LinkDatabase.Name);
        await database.CreateContainerIfNotExistsAsync(LinkDatabase.LinksContainer);
        await database.CreateContainerIfNotExistsAsync(LinkDatabase.IdempotencyContainer);
        await database.CreateContainerIfNotExistsAsync(LinkDatabase.ClicksContainer);
    }

    public WebApplicationFactory<LinkCreator> CreateLinksService(GenerateCode? generateCode = null, int createsPerMinute = 100_000) =>
        Configure(new WebApplicationFactory<LinkCreator>()).WithWebHostBuilder(host =>
        {
            host.UseSetting("PublicBaseUrl", "https://snipr.test");
            host.UseSetting("CreatesPerMinute", createsPerMinute.ToString());
            if (generateCode is not null)
            {
                host.ConfigureTestServices(services => services.AddSingleton(generateCode));
            }
        });

    public WebApplicationFactory<ClickPublisher> CreateRedirectService(string eventHubs) =>
        Configure(new WebApplicationFactory<ClickPublisher>())
            .WithWebHostBuilder(host => host.UseSetting($"ConnectionStrings:{Click.HubName}", eventHubs));

    /// <summary>A worker that has saved no position yet, so it reads every click from the beginning.</summary>
    public async Task<WebApplicationFactory<ClickCounter>> CreateNewWorkerAsync(string? eventHubs = null, string? blobs = null)
    {
        var checkpoints = $"checkpoints-{Guid.NewGuid():N}";
        await new BlobContainerClient(Blobs, checkpoints).CreateAsync();
        return Configure(new WebApplicationFactory<ClickCounter>()).WithWebHostBuilder(host => host
            .UseSetting($"ConnectionStrings:{Click.HubName}", eventHubs ?? EventHubs)
            .UseSetting("ConnectionStrings:blobs", blobs ?? Blobs)
            .UseSetting("Aspire:Azure:Messaging:EventHubs:EventProcessorClient:BlobContainerName", checkpoints)
            .UseSetting("Window", "00:00:00.2"));
    }

    public async Task<string> StoreLinkAsync(DateTimeOffset? expiresAt = null, bool disabled = false, string prefix = "test", DateTimeOffset? createdAt = null)
    {
        var link = new Link
        {
            Id = prefix + Guid.NewGuid().ToString("N")[..12],
            Url = "https://example.com/target",
            CreationId = "test",
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            ExpiresAt = expiresAt,
            Disabled = disabled,
        };
        await LinksContainer.CreateItemAsync(link);
        return link.Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _links.DisposeAsync();
        await _redirect.DisposeAsync();
        await Task.WhenAll(_emulator.DisposeAsync().AsTask(), _eventHubs.DisposeAsync().AsTask());
        await _azurite.DisposeAsync();
        await _network.DisposeAsync();
    }

    private WebApplicationFactory<T> Configure<T>(WebApplicationFactory<T> factory)
        where T : class =>
        factory.WithWebHostBuilder(host => host
            .UseEnvironment("Production")
            .UseSetting($"ConnectionStrings:{LinkDatabase.ConnectionName}", CosmosConnectionString));
}
