using System.Net;
using Microsoft.Azure.Cosmos;
using Snipr.Data;

namespace Snipr.Analytics;

public sealed class DailyTotals(CosmosClient cosmos)
{
    private readonly Container _clicks = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Clicks);

    /// <summary>Safe to repeat: clicks at or below the saved sequence number are not added again.</summary>
    public async Task AddAsync(string code, DateOnly day, string partition, IReadOnlyCollection<long> sequences, CancellationToken cancellationToken)
    {
        var id = DailyClicks.IdFor(code, day, partition);
        var key = new PartitionKey(code);

        while (true)
        {
            var saved = await FindAsync(id, key, cancellationToken);
            var lastSequence = saved?.Resource.LastSequence ?? -1;
            var added = sequences.Count(sequence => sequence > lastSequence);
            if (added == 0)
            {
                return;
            }

            var total = new DailyClicks
            {
                Id = id,
                Code = code,
                Day = day,
                Clicks = (saved?.Resource.Clicks ?? 0) + added,
                LastSequence = sequences.Max(),
            };
            try
            {
                await (saved is null
                    ? _clicks.CreateItemAsync(total, key, cancellationToken: cancellationToken)
                    : _clicks.ReplaceItemAsync(total, id, key, new ItemRequestOptions { IfMatchEtag = saved.ETag }, cancellationToken));
                return;
            }
            catch (CosmosException e) when (e.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed)
            {
                // Another worker saved this total first, or our own write succeeded and its answer was lost.
            }
        }
    }

    private async Task<ItemResponse<DailyClicks>?> FindAsync(string id, PartitionKey key, CancellationToken cancellationToken)
    {
        try
        {
            return await _clicks.ReadItemAsync<DailyClicks>(id, key, cancellationToken: cancellationToken);
        }
        catch (CosmosException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
