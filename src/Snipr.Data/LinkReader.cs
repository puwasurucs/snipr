using System.Net;
using System.Text.Json;
using Microsoft.Azure.Cosmos;

namespace Snipr.Data;

public sealed class LinkReader(CosmosClient cosmos)
{
    private readonly Container _links = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Links);

    public async Task<Link?> FindAsync(string code, CancellationToken cancellationToken)
    {
        // The stream API reports "not found" as a status. The typed API throws, which is costly when someone
        // scans random codes. WaitAsync, because the client does not look at the token while it is still connecting.
        using var response = await _links.ReadItemStreamAsync(code, new PartitionKey(code), cancellationToken: cancellationToken)
            .WaitAsync(cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await JsonSerializer.DeserializeAsync<Link>(response.Content, LinkDatabase.JsonOptions, cancellationToken);
    }
}
