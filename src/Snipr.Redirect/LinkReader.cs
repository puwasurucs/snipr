using System.Net;
using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Snipr.Data;

namespace Snipr.Redirect;

public sealed class LinkReader(CosmosClient cosmos)
{
    private readonly Container _links = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Links);

    public async Task<Link?> FindAsync(string code, CancellationToken cancellationToken)
    {
        // The stream API reports "not found" as a status. The typed API throws, which is costly when someone
        // scans random codes.
        using var response = await _links.ReadItemStreamAsync(code, new PartitionKey(code), cancellationToken: cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await JsonSerializer.DeserializeAsync<Link>(response.Content, LinkDatabase.JsonOptions, cancellationToken);
    }
}
