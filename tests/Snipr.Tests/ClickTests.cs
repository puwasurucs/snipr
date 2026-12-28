using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Azure.Messaging.EventHubs.Consumer;
using Azure.Messaging.EventHubs.Producer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Snipr.Data;
using Snipr.Redirect;
using Xunit;

namespace Snipr.Tests;

public class ClickTests(SniprFixture snipr)
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_PublishOnlyFollowedLinks()
    {
        var started = DateTimeOffset.UtcNow;
        var checkedOnly = await snipr.StoreLinkAsync();
        var expired = await snipr.StoreLinkAsync(expiresAt: started.AddSeconds(-1));
        var followed = await snipr.StoreLinkAsync();

        using var head = await snipr.Redirect.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/{checkedOnly}"), CancellationToken);
        await GetStatusAsync(snipr.Redirect, $"/{expired}");
        await GetStatusAsync(snipr.Redirect, $"/{followed}");

        var clicks = await ReadClicksUntilAsync(followed);
        Assert.InRange(clicks[^1].At, started, DateTimeOffset.UtcNow);
        Assert.DoesNotContain(clicks, click => click.Code == checkedOnly || click.Code == expired);
    }

    [Fact]
    public async Task Should_PublishBufferedClicks_When_Stopping()
    {
        var code = await snipr.StoreLinkAsync();
        await using (var service = snipr.CreateRedirectService(snipr.EventHubs))
        {
            using var client = service.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            await GetStatusAsync(client, $"/{code}");
        }

        await ReadClicksUntilAsync(code);
    }

    [Fact]
    public async Task Should_KeepRedirecting_When_EventHubsIsUnreachable()
    {
        var code = await snipr.StoreLinkAsync();
        using var publishFailed = new PublishFailure();
        await using var service = snipr.CreateRedirectService(SniprFixture.UnreachableEventHubs)
            .WithWebHostBuilder(host => host
                .UseSetting("Aspire:Azure:Messaging:EventHubs:EventHubProducerClient:ClientOptions:RetryOptions:MaximumRetries", "0")
                .UseSetting("Aspire:Azure:Messaging:EventHubs:EventHubProducerClient:ClientOptions:RetryOptions:TryTimeout", "00:00:01")
                .ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(publishFailed)));
        using var client = service.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.Found, await GetStatusAsync(client, $"/{code}"));
        await publishFailed.Logged.WaitAsync(TimeSpan.FromSeconds(60), CancellationToken);

        Assert.Equal(HttpStatusCode.Found, await GetStatusAsync(client, $"/{code}"));
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(client, "/health"));
    }

    [Fact]
    public async Task Should_DropAndCountClicks_When_BufferIsFull()
    {
        var dropped = await CountDroppedAsync(publisher =>
        {
            Record(publisher, ClickPublisher.Capacity + 3);
            return Task.CompletedTask;
        });

        Assert.Equal(3, dropped);
    }

    [Fact]
    public async Task Should_CountUnsentClicks_When_StoppingWithoutEventHubs()
    {
        var dropped = await CountDroppedAsync(async publisher =>
        {
            await publisher.StartAsync(CancellationToken);
            Record(publisher, 3);
            await publisher.StopAsync(CancellationToken);
        });

        Assert.Equal(3, dropped);
    }

    private static async Task<long> CountDroppedAsync(Func<ClickPublisher, Task> act)
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meters = services.GetRequiredService<IMeterFactory>();
        await using var producer = new EventHubProducerClient(
            SniprFixture.UnreachableEventHubs,
            new EventHubProducerClientOptions { RetryOptions = { MaximumRetries = 0, TryTimeout = TimeSpan.FromSeconds(1) } });
        using var publisher = new ClickPublisher(producer, meters, NullLogger<ClickPublisher>.Instance);

        var dropped = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (instrument.Name == ClickPublisher.DroppedMetric && instrument.Meter.Scope == meters)
            {
                self.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, count, _, _) => Interlocked.Add(ref dropped, count));
        listener.Start();

        await act(publisher);
        return dropped;
    }

    private static void Record(ClickPublisher publisher, int clicks)
    {
        for (var i = 0; i < clicks; i++)
        {
            publisher.Record("code");
        }
    }

    private async Task<List<Click>> ReadClicksUntilAsync(string code)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var consumer = new EventHubConsumerClient(SniprFixture.TestConsumerGroup, snipr.EventHubs);

        var clicks = new List<Click>();
        await foreach (var received in consumer.ReadEventsAsync(startReadingAtEarliestEvent: true, cancellationToken: timeout.Token))
        {
            if (received.Data.EventBody.ToString() == SniprFixture.UnreadableEvent)
            {
                continue;
            }

            clicks.Add(received.Data.EventBody.ToObjectFromJson<Click>(JsonSerializerOptions.Web)!);
            if (clicks[^1].Code == code)
            {
                break;
            }
        }

        return clicks;
    }

    private static async Task<HttpStatusCode> GetStatusAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, CancellationToken);
        return response.StatusCode;
    }

    private sealed class PublishFailure : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource _logged = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Logged => _logged.Task;

        public ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(ClickPublisher).FullName ? this : NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _logged.TrySetResult();

        public void Dispose()
        {
        }
    }
}
