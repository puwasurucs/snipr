using Microsoft.Azure.Cosmos;
using Snipr.Data;

namespace Snipr.Links;

public sealed record LinkStats(string Code, DateOnly From, long Clicks, IReadOnlyList<DayStats> Days);

public sealed record DayStats(DateOnly Day, long Clicks);

public sealed class LinkStatistics(CosmosClient cosmos)
{
    // A link can live for years, with a document per stream partition for each day. This limits what one request reads.
    private const int MaxDays = 30;

    private readonly Container _clicks = cosmos.GetContainer(LinkDatabase.Name, LinkDatabase.Clicks);

    public async Task<LinkStats> GetAsync(Link link, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var from = DateOnly.FromDateTime(now.UtcDateTime).AddDays(1 - MaxDays);
        var created = DateOnly.FromDateTime(link.CreatedAt.UtcDateTime);
        if (created > from)
        {
            // An expired alias can be claimed again. Older clicks belong to the link that had it before.
            from = created;
        }

        var query = new QueryDefinition("SELECT c.day, c.clicks FROM c WHERE c.code = @code AND c.day >= @from")
            .WithParameter("@code", link.Id)
            .WithParameter("@from", from);
        using var pages = _clicks.GetItemQueryIterator<DayStats>(
            query,
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(link.Id) });

        var perPartition = new List<DayStats>();
        while (pages.HasMoreResults)
        {
            perPartition.AddRange(await pages.ReadNextAsync(cancellationToken));
        }

        var days = perPartition
            .GroupBy(total => total.Day, (day, totals) => new DayStats(day, totals.Sum(total => total.Clicks)))
            .OrderBy(total => total.Day)
            .ToList();
        return new LinkStats(link.Id, from, days.Sum(day => day.Clicks), days);
    }
}
