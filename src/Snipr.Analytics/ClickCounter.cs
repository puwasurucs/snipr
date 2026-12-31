using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Processor;
using Snipr.Data;

namespace Snipr.Analytics;

/// <summary>Groups clicks per link and day, then saves the totals before the position, so a crash repeats clicks instead of losing them.</summary>
public sealed partial class ClickCounter : IHostedService
{
    public const string UnsavedAgeMetric = "snipr.clicks.unsaved.age";
    public const string ErrorsMetric = "snipr.clicks.errors";

    private const string Read = "read";
    private const string Save = "save";

    // A backlog is read much faster than new clicks arrive, so the window's length alone does not limit its memory.
    private const int MaxClicksPerWindow = 50_000;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly EventProcessorClient _processor;
    private readonly DailyTotals _totals;
    private readonly ILogger<ClickCounter> _logger;
    private readonly TimeSpan _window;
    private readonly ConcurrentDictionary<string, Window> _windows = new();
    private readonly Counter<long> _errors;

    public ClickCounter(
        EventProcessorClient processor, DailyTotals totals, IConfiguration configuration, IMeterFactory meters, ILogger<ClickCounter> logger)
    {
        _processor = processor;
        _totals = totals;
        _logger = logger;
        _window = configuration.GetValue<TimeSpan>("Window");

        // Not in StartAsync, because the processor refuses a second registration when it is started again.
        _processor.PartitionInitializingAsync += StartWindowAsync;
        _processor.ProcessEventAsync += ProcessAsync;
        _processor.ProcessErrorAsync += LogErrorAsync;
        _processor.PartitionClosingAsync += ForgetWindowAsync;

        var meter = meters.Create("Snipr.Analytics");
        _errors = meter.CreateCounter<long>(ErrorsMetric);
        meter.CreateObservableGauge(
            UnsavedAgeMetric,
            () => _windows.Values.Select(window => window.UnsavedAge.TotalSeconds).DefaultIfEmpty().Max(),
            unit: "s",
            description: "How long the oldest click that was read has waited to be saved.");
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // An increase is measured from the first value reported, so without a zero the first error would not show.
        CountErrors(0, Read);
        CountErrors(0, Save);
        return _processor.StartProcessingAsync(cancellationToken);
    }

    // What is still in memory is not saved here: its position is not either, so the next worker reads it again.
    public Task StopAsync(CancellationToken cancellationToken) => _processor.StopProcessingAsync(cancellationToken);

    // Reading resumes at the saved position, so clicks left from an earlier ownership would be counted twice.
    private Task StartWindowAsync(PartitionInitializingEventArgs args)
    {
        _windows[args.PartitionId] = new Window();
        return Task.CompletedTask;
    }

    // A window left behind would keep ageing, and look like a stuck partition.
    private Task ForgetWindowAsync(PartitionClosingEventArgs args)
    {
        _windows.TryRemove(args.PartitionId, out _);
        return Task.CompletedTask;
    }

    private async Task ProcessAsync(ProcessEventArgs args)
    {
        var window = _windows[args.Partition.PartitionId];
        if (args.HasEvent)
        {
            window.Last = args;
            window.Oldest ??= args.Data;
            if (Parse(args) is { } click)
            {
                window.Add(click, args.Data.SequenceNumber);
            }
        }

        var isFull = window.Age.Elapsed >= _window || window.Count >= MaxClicksPerWindow;
        if (window.Last is { } last && isFull && await SaveAsync(window, last, args.CancellationToken))
        {
            _windows[args.Partition.PartitionId] = new Window();
        }
    }

    private Click? Parse(ProcessEventArgs args)
    {
        try
        {
            if (args.Data.EventBody.ToObjectFromJson<Click>(JsonSerializerOptions.Web) is { Code: { } code } click && ShortCode.IsValid(code))
            {
                return click;
            }
        }
        catch (JsonException)
        {
        }

        // Repeating an unreadable event cannot succeed, and would block every click behind it.
        LogUnreadable(args.Partition.PartitionId, args.Data.SequenceNumber);
        return null;
    }

    // Waiting here stops this partition from reading more, so during an outage the backlog stays in Event Hubs, not in memory.
    private async Task<bool> SaveAsync(Window window, ProcessEventArgs last, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                // One at a time, because every partition does this at once: more in parallel would arrive as a burst.
                foreach (var ((code, day), sequences) in window.Clicks)
                {
                    await _totals.AddAsync(code, day, last.Partition.PartitionId, sequences, stopping);
                    // A retry then continues here instead of repeating the whole window.
                    window.Clicks.Remove((code, day));
                }

                await last.UpdateCheckpointAsync(stopping);
                return true;
            }
            catch (Exception) when (stopping.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                LogSaveFailed(e, last.Partition.PartitionId);
                CountErrors(1, Save);
                await Task.Delay(RetryDelay * (1 + Random.Shared.NextDouble()), stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        return false;
    }

    private Task LogErrorAsync(ProcessErrorEventArgs args)
    {
        LogProcessorError(args.Exception, args.Operation, args.PartitionId);
        CountErrors(1, Read);
        return Task.CompletedTask;
    }

    private void CountErrors(int errors, string step) => _errors.Add(errors, new KeyValuePair<string, object?>("step", step));

    [LoggerMessage(LogLevel.Warning, "Skipped an unreadable event in partition {Partition} at {Sequence}")]
    private partial void LogUnreadable(string partition, long sequence);

    [LoggerMessage(LogLevel.Error, "Could not save clicks from partition {Partition}; trying again")]
    private partial void LogSaveFailed(Exception exception, string partition);

    [LoggerMessage(LogLevel.Error, "Event processor failed during {Operation} for partition {Partition}")]
    private partial void LogProcessorError(Exception exception, string operation, string? partition);

    private sealed class Window
    {
        public Stopwatch Age { get; } = Stopwatch.StartNew();

        public ProcessEventArgs? Last { get; set; }

        public EventData? Oldest { get; set; }

        public TimeSpan UnsavedAge => Oldest is { } oldest ? DateTimeOffset.UtcNow - oldest.EnqueuedTime : TimeSpan.Zero;

        public int Count { get; private set; }

        // Every sequence number is kept because a replay can overlap a saved total, and only the clicks after it may be added.
        public Dictionary<(string Code, DateOnly Day), List<long>> Clicks { get; } = [];

        public void Add(Click click, long sequence)
        {
            var key = (click.Code, DateOnly.FromDateTime(click.At.UtcDateTime));
            if (!Clicks.TryGetValue(key, out var sequences))
            {
                Clicks[key] = sequences = [];
            }

            sequences.Add(sequence);
            Count++;
        }
    }
}
