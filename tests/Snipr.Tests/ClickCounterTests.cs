using System.Net;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Snipr.Analytics;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class ClickCounterTests(SniprFixture snipr)
{
    private static readonly DateOnly Today = new(2026, 12, 28);

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_KeepTotals_When_EveryClickIsReadAgain()
    {
        var code = await snipr.StoreLinkAsync();
        await using (var worker = await snipr.CreateNewWorkerAsync())
        {
            worker.CreateClient();
            for (var i = 0; i < 3; i++)
            {
                using var response = await snipr.Redirect.GetAsync($"/{code}", CancellationToken);
            }

            await WaitForClicksAsync(code, 3);
        }

        await using var restarted = await snipr.CreateNewWorkerAsync();
        restarted.CreateClient();
        await WaitUntilCaughtUpAsync();

        Assert.Equal(3, await CountAsync(code));
    }

    [Fact]
    public async Task Should_CountLaterClicks_When_AnEventIsUnreadable()
    {
        var code = NewCode();
        await SendAsync(new EventData(SniprFixture.UnreadableEvent), new EventData("{}"), new EventData("""{"code":"a/b"}"""), Event(code));

        await using var worker = await snipr.CreateNewWorkerAsync();
        worker.CreateClient();

        await WaitForClicksAsync(code, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_CountEveryClickOnce_When_DatabaseRecovers(bool restartDuringOutage)
    {
        var code = NewCode();
        await SendAsync(Event(code), Event(code));

        var outage = new Outage(code);
        using var cosmos = new CosmosClient(snipr.CosmosConnectionString, new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            UseSystemTextJsonSerializerWithOptions = LinkDatabase.JsonOptions,
            CustomHandlers = { outage },
        });
        await using var worker = (await snipr.CreateNewWorkerAsync())
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        var failedSaves = 0L;
        using var errors = new MetricReader(worker.Services, ClickCounter.ErrorsMetric, (count, tags) =>
        {
            if (tags["step"] is "save")
            {
                Interlocked.Add(ref failedSaves, (long)count);
            }
        });
        worker.CreateClient();
        await outage.Noticed.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken);
        Assert.True(ReadUnsavedAge(worker.Services) > 0);

        if (restartDuringOutage)
        {
            var counter = worker.Services.GetServices<IHostedService>().OfType<ClickCounter>().Single();
            await counter.StopAsync(CancellationToken);
            // The host can stop a service twice.
            await counter.StopAsync(CancellationToken);
            await counter.StartAsync(CancellationToken);
        }

        await SendAsync(Event(code));
        outage.End();

        await WaitForClicksAsync(code, 3);
        await WaitUntilCaughtUpAsync();
        Assert.Equal(3, await CountAsync(code));
        Assert.True(failedSaves > 0);
        // Waiting, because other tests send clicks to the same stream.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (ReadUnsavedAge(worker.Services) > 0)
        {
            await poll.WaitForNextTickAsync(CancellationToken);
        }
    }

    [Fact]
    public async Task Should_AddOnlyNewClicks_When_ReplayOverlapsSavedTotal()
    {
        var code = NewCode();
        var totals = new DailyTotals(snipr.Cosmos);

        await totals.AddAsync(code, Today, "0", [0, 5, 9], CancellationToken);
        await totals.AddAsync(code, Today, "0", [0, 5, 9, 12, 13], CancellationToken);
        await totals.AddAsync(code, Today, "0", [5, 9], CancellationToken);

        Assert.Equal(5, await CountAsync(code));
    }

    [Fact]
    public async Task Should_CountOnce_When_WorkersSaveTheSameClicksTogether()
    {
        var code = NewCode();
        var totals = new DailyTotals(snipr.Cosmos);

        await Task.WhenAll(Enumerable.Range(1, 10)
            .Select(last => totals.AddAsync(code, Today, "0", [.. Enumerable.Range(1, last).Select(i => (long)i)], CancellationToken)));

        Assert.Equal(10, await CountAsync(code));
    }

    [Fact]
    public async Task Should_KeepDaysAndPartitionsApart()
    {
        var code = NewCode();
        var totals = new DailyTotals(snipr.Cosmos);

        await totals.AddAsync(code, Today, "0", [7], CancellationToken);
        await totals.AddAsync(code, Today, "1", [7], CancellationToken);
        await totals.AddAsync(code, Today.AddDays(1), "0", [7], CancellationToken);

        Assert.Equal(3, await CountAsync(code));
    }

    private static double ReadUnsavedAge(IServiceProvider services)
    {
        var age = double.NaN;
        using var metrics = new MetricReader(services, ClickCounter.UnsavedAgeMetric, (value, _) => age = value);
        metrics.Observe();
        return age;
    }

    private static string NewCode() => $"test{Guid.NewGuid():N}"[..16];

    private static EventData Event(string code) => new(JsonSerializer.SerializeToUtf8Bytes(new Click(code, DateTimeOffset.UtcNow), JsonSerializerOptions.Web));

    private async Task SendAsync(params EventData[] events)
    {
        await using var producer = new EventHubProducerClient(snipr.EventHubs);
        await producer.SendAsync(events, CancellationToken);
    }

    // The hub has one partition, read in order. A click saved in a later window proves that everything sent before the first is saved.
    private async Task WaitUntilCaughtUpAsync()
    {
        for (var i = 0; i < 2; i++)
        {
            var marker = NewCode();
            await SendAsync(Event(marker));
            await WaitForClicksAsync(marker, 1);
        }
    }

    private async Task WaitForClicksAsync(string code, long expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await CountAsync(code) < expected)
        {
            await poll.WaitForNextTickAsync(timeout.Token);
        }
    }

    private async Task<long> CountAsync(string code)
    {
        using var totals = snipr.ClicksContainer.GetItemQueryIterator<DailyClicks>(
            new QueryDefinition("SELECT * FROM c WHERE c.code = @code").WithParameter("@code", code),
            requestOptions: new QueryRequestOptions { PartitionKey = new PartitionKey(code) });
        var clicks = 0L;
        while (totals.HasMoreResults)
        {
            clicks += (await totals.ReadNextAsync(CancellationToken)).Sum(total => total.Clicks);
        }

        return clicks;
    }

    private sealed class Outage(string code) : RequestHandler
    {
        private readonly TaskCompletionSource _noticed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _over;

        public Task Noticed => _noticed.Task;

        public void End() => _over = true;

        public override Task<ResponseMessage> SendAsync(RequestMessage request, CancellationToken cancellationToken)
        {
            if (_over || !request.RequestUri.ToString().Contains(code))
            {
                return base.SendAsync(request, cancellationToken);
            }

            _noticed.TrySetResult();
            return Task.FromResult(new ResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
