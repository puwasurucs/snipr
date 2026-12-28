using System.Net;
using System.Net.Http.Json;
using Microsoft.Azure.Cosmos;
using Snipr.Data;
using Snipr.Links;
using Xunit;

namespace Snipr.Tests;

public class LinkStatisticsTests(SniprFixture snipr)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_AddUpPartitionsPerDay()
    {
        var code = NewCode();
        await StoreClicksAsync(code, Today, partition: 0, clicks: 3);
        await StoreClicksAsync(code, Today, partition: 31, clicks: 4);
        await StoreClicksAsync(code, Today.AddDays(-2), partition: 0, clicks: 10);
        await StoreClicksAsync(NewCode(), Today, partition: 0, clicks: 100);

        var stats = await GetAsync(code, createdDaysAgo: 5);

        Assert.Equal(17, stats.Clicks);
        Assert.Equal(Today.AddDays(-5), stats.From);
        Assert.Equal([new DayStats(Today.AddDays(-2), 10), new DayStats(Today, 7)], stats.Days);
    }

    [Fact]
    public async Task Should_LeaveOutClicksOfPreviousLink_When_AliasIsReused()
    {
        var code = NewCode();
        await StoreClicksAsync(code, Today.AddDays(-2), partition: 0, clicks: 50);
        await StoreClicksAsync(code, Today.AddDays(-1), partition: 0, clicks: 2);

        Assert.Equal(2, (await GetAsync(code, createdDaysAgo: 1)).Clicks);
    }

    [Fact]
    public async Task Should_CoverLast30Days_When_LinkIsOlder()
    {
        var code = NewCode();
        await StoreClicksAsync(code, Today.AddDays(-30), partition: 0, clicks: 50);
        await StoreClicksAsync(code, Today.AddDays(-29), partition: 0, clicks: 2);

        var stats = await GetAsync(code, createdDaysAgo: 400);

        Assert.Equal(2, stats.Clicks);
        Assert.Equal(Today.AddDays(-29), stats.From);
    }

    [Fact]
    public async Task Should_ReturnZero_When_LinkHasNoClicks()
    {
        var stats = await RequestAsync(await snipr.StoreLinkAsync());

        Assert.Equal(0, stats.Clicks);
        Assert.Empty(stats.Days);
    }

    [Fact]
    public async Task Should_StillReturnStats_When_LinkHasExpired()
    {
        var code = await snipr.StoreLinkAsync(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), createdAt: DateTimeOffset.UtcNow.AddDays(-5));
        await StoreClicksAsync(code, DateOnly.FromDateTime(DateTime.UtcNow), partition: 0, clicks: 1);

        Assert.Equal(1, (await RequestAsync(code)).Clicks);
    }

    [Theory]
    [InlineData("unknown-code")]
    [InlineData("abc")]
    [InlineData("not.valid")]
    public async Task Should_ReturnNotFound_When_LinkDoesNotExist(string code)
    {
        using var response = await snipr.Links.GetAsync($"/api/links/{code}/stats", CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string NewCode() => $"test{Guid.NewGuid():N}"[..16];

    private Task<LinkStats> GetAsync(string code, int createdDaysAgo)
    {
        var link = new Link { Id = code, Url = "https://example.com", CreationId = "test", CreatedAt = Now.AddDays(-createdDaysAgo) };
        return new LinkStatistics(snipr.Cosmos).GetAsync(link, Now, CancellationToken);
    }

    private async Task<LinkStats> RequestAsync(string code) =>
        (await snipr.Links.GetFromJsonAsync<LinkStats>($"/api/links/{code}/stats", CancellationToken))!;

    private Task StoreClicksAsync(string code, DateOnly day, int partition, long clicks) =>
        snipr.ClicksContainer.CreateItemAsync(
            new DailyClicks
            {
                Id = DailyClicks.IdFor(code, day, partition.ToString()),
                Code = code,
                Day = day,
                Clicks = clicks,
                LastSequence = 0,
            },
            new PartitionKey(code),
            cancellationToken: CancellationToken);
}
