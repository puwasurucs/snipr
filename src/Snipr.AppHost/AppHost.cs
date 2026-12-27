using Aspire.Hosting.Azure;
using Microsoft.Azure.Cosmos;
using Snipr.Data;

var builder = DistributedApplication.CreateBuilder(args);

// RunAsEmulator is mandatory. Without it, Aspire creates a real Cosmos DB account with whatever Azure login it finds.
var cosmos = builder.AddAzureCosmosDB(LinkDatabase.ConnectionName).RunAsEmulator();
var database = cosmos.AddCosmosDatabase(LinkDatabase.Name);
var links = AddContainer(database, LinkDatabase.LinksContainer);
var idempotency = AddContainer(database, LinkDatabase.IdempotencyContainer);

var redirect = builder.AddDotnetProject("redirect", "../Snipr.Redirect/Snipr.Redirect.csproj")
    .WithHttpHealthCheck("/health")
    .WithReference(cosmos)
    .WaitFor(links);

builder.AddDotnetProject("links", "../Snipr.Links/Snipr.Links.csproj")
    .WithHttpHealthCheck("/health")
    .WithEnvironment("PublicBaseUrl", redirect.GetEndpoint("http"))
    .WithReference(cosmos)
    .WaitFor(links)
    .WaitFor(idempotency);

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
