using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Snipr.Data;
using Snipr.Links;
using Snipr.Redirect;
using Snipr.Tests;
using Xunit;

[assembly: AssemblyFixture(typeof(SniprFixture))]

namespace Snipr.Tests;

public sealed class SniprFixture : IAsyncLifetime
{
    private const string EmulatorImage = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-EN20261123";
    private const int GatewayPort = 8081;
    private const int HealthPort = 8080;

    // The emulator's published key. It is the same for everyone and protects nothing.
    private const string EmulatorKey = "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==";

    private readonly IContainer _emulator = new ContainerBuilder(EmulatorImage)
        .WithEnvironment("PROTOCOL", "https")
        .WithEnvironment("ENABLE_EXPLORER", "false")
        .WithEnvironment("ENABLE_TELEMETRY", "false")
        .WithPortBinding(GatewayPort, assignRandomHostPort: true)
        .WithPortBinding(HealthPort, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(HealthPort).ForPath("/ready")))
        .Build();

    private WebApplicationFactory<LinkCreator> _links = null!;
    private WebApplicationFactory<LinkReader> _redirect = null!;

    public HttpClient Links { get; private set; } = null!;

    public HttpClient Redirect { get; private set; } = null!;

    public CosmosClient Cosmos { get; private set; } = null!;

    public Container LinksContainer => Cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Links);

    public async ValueTask InitializeAsync()
    {
        await _emulator.StartAsync();

        _links = CreateLinksService();
        _redirect = Configure(new WebApplicationFactory<LinkReader>());
        Links = _links.CreateClient();
        Redirect = _redirect.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Cosmos = _links.Services.GetRequiredService<CosmosClient>();
        Database database = await Cosmos.CreateDatabaseIfNotExistsAsync(LinkDatabase.Name);
        await database.CreateContainerIfNotExistsAsync(LinkDatabase.LinksContainer);
        await database.CreateContainerIfNotExistsAsync(LinkDatabase.IdempotencyContainer);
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

    public async ValueTask DisposeAsync()
    {
        await _links.DisposeAsync();
        await _redirect.DisposeAsync();
        await _emulator.DisposeAsync();
    }

    private WebApplicationFactory<T> Configure<T>(WebApplicationFactory<T> factory)
        where T : class =>
        factory.WithWebHostBuilder(host => host
            .UseEnvironment("Production")
            .UseSetting(
                $"ConnectionStrings:{LinkDatabase.ConnectionName}",
                $"AccountEndpoint=https://{_emulator.Hostname}:{_emulator.GetMappedPublicPort(GatewayPort)}/;AccountKey={EmulatorKey};DisableServerCertificateValidation=True"));
}
