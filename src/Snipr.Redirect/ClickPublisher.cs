using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Threading.Channels;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Snipr.Data;

namespace Snipr.Redirect;

/// <summary>Sends clicks to Event Hubs in the background. Clicks are lost rather than ever delaying a redirect.</summary>
public sealed partial class ClickPublisher(EventHubProducerClient producer, IMeterFactory meters, ILogger<ClickPublisher> logger)
    : BackgroundService
{
    public const string DroppedMetric = "snipr.clicks.dropped";

    public const int Capacity = 50_000;

    private static readonly TimeSpan CollectFor = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(5);

    private readonly Channel<Click> _buffer = Channel.CreateBounded<Click>(new BoundedChannelOptions(Capacity) { SingleReader = true });
    private readonly Counter<long> _dropped = meters.Create("Snipr.Redirect").CreateCounter<long>(DroppedMetric);

    public void Record(string code)
    {
        if (!_buffer.Writer.TryWrite(new Click(code, DateTimeOffset.UtcNow)))
        {
            CountDropped(1, "buffer_full");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _buffer.Writer.TryComplete();
        await base.StopAsync(cancellationToken);

        if (_buffer.Reader.Count is > 0 and var unsent)
        {
            CountDropped(unsent, "shutdown");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Stopping does not cancel a send at once, so that a deployment does not lose what is still buffered.
        using var deadline = new CancellationTokenSource();
        using var _ = stoppingToken.Register(() => deadline.CancelAfter(ShutdownLimit));

        while (await _buffer.Reader.WaitToReadAsync())
        {
            await Task.Delay(CollectFor, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            try
            {
                await PublishBufferedAsync(deadline.Token);
            }
            // An exception that escapes a background service stops the host, and redirects with it.
            catch (Exception exception)
            {
                LogPublishFailed(exception);
                if (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    private async Task PublishBufferedAsync(CancellationToken cancellationToken)
    {
        while (_buffer.Reader.TryPeek(out _))
        {
            using var batch = await producer.CreateBatchAsync(cancellationToken);
            while (_buffer.Reader.TryPeek(out var click)
                && batch.TryAdd(new EventData(JsonSerializer.SerializeToUtf8Bytes(click, JsonSerializerOptions.Web))))
            {
                _buffer.Reader.TryRead(out _);
            }

            try
            {
                await producer.SendAsync(batch, cancellationToken);
            }
            catch
            {
                CountDropped(batch.Count, "publish_failed");
                throw;
            }
        }
    }

    private void CountDropped(int clicks, string reason) => _dropped.Add(clicks, new KeyValuePair<string, object?>("reason", reason));

    [LoggerMessage(LogLevel.Warning, "Could not publish clicks. Redirects are not affected.")]
    private partial void LogPublishFailed(Exception exception);
}
