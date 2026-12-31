using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class TelemetryTests(SniprFixture snipr)
{
    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_MeasureDatabaseCallWithoutShortCode_When_LinkIsFollowed()
    {
        var code = await snipr.StoreLinkAsync();
        await using var service = snipr.CreateRedirectService(snipr.EventHubs);
        using var client = service.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var units = new ConcurrentQueue<(double Value, Dictionary<string, object?> Tags)>();
        var durations = new ConcurrentQueue<(double Value, Dictionary<string, object?> Tags)>();
        using var unitReader = new MetricReader(service.Services, LinkDatabase.RequestUnitsMetric, (value, tags) => units.Enqueue((value, tags)));
        using var durationReader = new MetricReader(service.Services, LinkDatabase.DurationMetric, (value, tags) => durations.Enqueue((value, tags)));

        using var found = await client.GetAsync($"/{code}", CancellationToken);
        using var missing = await client.GetAsync($"/{code}x", CancellationToken);

        Assert.Equal(HttpStatusCode.Found, found.StatusCode);
        Assert.Equal(2, units.Count);
        Assert.All(units, unit => Assert.True(unit.Value > 0));
        Assert.Equal([200, 404], durations.Select(duration => duration.Tags["status"]));
        Assert.All(durations, duration => Assert.Equal("links", duration.Tags["container"]));
        Assert.DoesNotContain(units.Concat(durations).SelectMany(measured => measured.Tags.Values), value => value!.ToString()!.Contains(code));
    }

    [Fact]
    public async Task Should_TraceOnlyASample_When_LinksAreFollowed()
    {
        var traces = new TraceCounter();
        await using var service = snipr.CreateRedirectService(snipr.EventHubs).WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(traces))));
        using var client = service.CreateClient();

        for (var i = 0; i < 2_000; i++)
        {
            // Not a valid code, so this costs no database call.
            using var response = await client.GetAsync("/a.b", CancellationToken);
        }

        // The upper limit is wide because tracing is process-wide, so services of other tests, which keep more, add to it.
        Assert.InRange(traces.Count, 1, 400);
    }

    [Fact]
    public async Task Should_NameTheReplica_When_SendingTelemetry()
    {
        await using var service = snipr.CreateRedirectService(snipr.EventHubs);

        var resource = service.Services.GetRequiredService<MeterProvider>().GetResource();

        Assert.Contains(resource.Attributes, attribute => attribute is { Key: "service.instance.id", Value: string { Length: > 0 } });
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(null, false)]
    public async Task Should_LogOnlyBugs_When_RedirectsFail(HttpStatusCode? database, bool isLogged)
    {
        using var logs = new FailureLog();
        using var cosmos = new CosmosClient(snipr.CosmosConnectionString, new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            CustomHandlers = { new Failure(database) },
        });
        await using var service = snipr.CreateRedirectService(snipr.EventHubs).WithWebHostBuilder(host => host
            .ConfigureTestServices(services => services.AddSingleton(cosmos).AddLogging(logging => logging.AddProvider(logs))));
        using var client = service.CreateClient();

        using var response = await client.GetAsync("/code", CancellationToken);

        Assert.True((int)response.StatusCode >= 500);
        Assert.Equal(isLogged, logs.Count > 0);
    }

    private sealed class Failure(HttpStatusCode? status) : RequestHandler
    {
        public override async Task<ResponseMessage> SendAsync(RequestMessage request, CancellationToken cancellationToken)
        {
            // The lookup at startup also comes here.
            if (request.RequestUri.ToString().EndsWith("/code") && status is null)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new ResponseMessage(request.RequestUri.ToString().EndsWith("/code") ? status!.Value : HttpStatusCode.NotFound);
        }
    }

    private sealed class FailureLog : ILoggerProvider, ILogger
    {
        private int _count;

        public int Count => _count;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && exception is not null)
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class TraceCounter : BaseProcessor<Activity>
    {
        private int _count;

        public int Count => _count;

        public override void OnEnd(Activity data) => Interlocked.Increment(ref _count);
    }
}
