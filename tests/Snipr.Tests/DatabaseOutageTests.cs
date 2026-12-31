using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.DependencyInjection;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class DatabaseOutageTests(SniprFixture snipr)
{
    private const string CosmosSetting = $"ConnectionStrings:{LinkDatabase.ConnectionName}";

    // Far below the minutes the database client would wait, and far enough above the limits for a busy build server.
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_FailFastAndRecover_When_DatabaseStopsAnswering()
    {
        var code = await snipr.StoreLinkAsync();
        await using var proxy = new OutageProxy(snipr.CosmosConnectionString);
        await using var service = snipr.CreateRedirectService(snipr.EventHubs)
            .WithWebHostBuilder(host => host.UseSetting(CosmosSetting, proxy.ConnectionString));
        using var client = CreateClient(service);
        await WaitForRedirectAsync(client, code);

        proxy.Freeze();
        using (var response = await client.GetAsync($"/{code}", CancellationToken))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        // The platform must neither restart the replica nor take it away: neither brings the database back.
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(client, "/alive"));
        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(client, "/health"));

        proxy.Resume();
        await WaitForRedirectAsync(client, code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_FailFast_When_DatabaseIsUnreachable(bool refusesConnections)
    {
        await using var proxy = new OutageProxy(snipr.CosmosConnectionString);
        await using var redirect = snipr.CreateRedirectService(snipr.EventHubs)
            .WithWebHostBuilder(host => host.UseSetting(CosmosSetting, proxy.ConnectionString));
        await using var links = snipr.CreateLinksService()
            .WithWebHostBuilder(host => host.UseSetting(CosmosSetting, proxy.ConnectionString));
        using var redirectClient = CreateClient(redirect);
        using var linksClient = CreateClient(links);
        if (refusesConnections)
        {
            proxy.Stop();
        }
        else
        {
            proxy.Freeze();
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await GetStatusAsync(redirectClient, "/code"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await GetStatusAsync(linksClient, "/api/links/code/stats"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await CreateAsync(linksClient, "code", "key"));
    }

    [Fact]
    public async Task Should_CreateOneLink_When_AnswerToFirstCreateIsLost()
    {
        var isLost = false;
        using var cosmos = CreateCosmos(async (request, send) =>
        {
            var answer = await send();
            if (isLost || request.Method != HttpMethod.Post || !request.RequestUri.ToString().Contains($"colls/{LinkDatabase.Links}"))
            {
                return answer;
            }

            isLost = true;
            await Task.Delay(Timeout.Infinite, CancellationToken);
            return answer;
        });
        await using var service = snipr.CreateLinksService()
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        using var client = CreateClient(service);
        var alias = $"test{Guid.NewGuid():N}"[..16];

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await CreateAsync(client, alias, key: alias));
        Assert.True(isLost);

        Assert.Equal(HttpStatusCode.Created, await CreateAsync(client, alias, key: alias));
        Assert.Equal(HttpStatusCode.Conflict, await CreateAsync(client, alias, key: alias + "2"));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, HttpStatusCode.InternalServerError)]
    public async Task Should_TellOverloadFromBug_When_DatabaseReturnsError(HttpStatusCode database, HttpStatusCode expected)
    {
        using var cosmos = CreateCosmos((_, _) => Task.FromResult(new ResponseMessage(database)));
        await using var redirect = snipr.CreateRedirectService(snipr.EventHubs)
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        await using var links = snipr.CreateLinksService()
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        using var redirectClient = CreateClient(redirect);
        using var linksClient = CreateClient(links);

        Assert.Equal(expected, await GetStatusAsync(redirectClient, "/code"));
        Assert.Equal(expected, await GetStatusAsync(linksClient, "/api/links/code/stats"));
    }

    [Theory]
    [InlineData(1, HttpStatusCode.Found)]
    [InlineData(int.MaxValue, HttpStatusCode.ServiceUnavailable)]
    public async Task Should_RetryOnlyWithinTheLimit_When_DatabaseThrottles(int times, HttpStatusCode expected)
    {
        var code = await snipr.StoreLinkAsync();
        using var throttle = new Throttle(code, times);
        using var http = new HttpClient(throttle);
        using var cosmos = new CosmosClient(snipr.CosmosConnectionString, new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            UseSystemTextJsonSerializerWithOptions = LinkDatabase.JsonOptions,
            HttpClientFactory = () => http,
        });
        await using var service = snipr.CreateRedirectService(snipr.EventHubs)
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        using var client = CreateClient(service);

        Assert.Equal(expected, await GetStatusAsync(client, $"/{code}"));
        // The database client also gives up by itself, but only after more attempts than this. Fewer means that the limit ended it.
        Assert.InRange(throttle.Attempts, 2, 9);
    }

    [Fact]
    public async Task Should_StopWaiting_When_DatabaseClientIgnoresCancellation()
    {
        var never = new TaskCompletionSource<ResponseMessage>();
        using var cosmos = CreateCosmos((request, send) => request.RequestUri.ToString().EndsWith("/code") ? never.Task : send());
        await using var service = snipr.CreateRedirectService(snipr.EventHubs)
            .WithWebHostBuilder(host => host.ConfigureTestServices(services => services.AddSingleton(cosmos)));
        using var client = CreateClient(service);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await GetStatusAsync(client, "/code"));
    }

    private static HttpClient CreateClient<T>(WebApplicationFactory<T> service)
        where T : class
    {
        var client = service.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.Timeout = Soon;
        return client;
    }

    private static async Task<HttpStatusCode> GetStatusAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, CancellationToken);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> CreateAsync(HttpClient client, string alias, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/links")
        {
            Content = JsonContent.Create(new { url = "https://example.com/", alias }),
            Headers = { { "Idempotency-Key", key } },
        };
        using var response = await client.SendAsync(request, CancellationToken);
        return response.StatusCode;
    }

    private static async Task WaitForRedirectAsync(HttpClient client, string code)
    {
        var waited = Stopwatch.StartNew();
        while (await GetStatusAsync(client, $"/{code}") != HttpStatusCode.Found)
        {
            Assert.True(waited.Elapsed < Soon, "Redirects did not come back after the database did.");
        }
    }

    private CosmosClient CreateCosmos(Func<RequestMessage, Func<Task<ResponseMessage>>, Task<ResponseMessage>> answer) => new(
        snipr.CosmosConnectionString,
        new CosmosClientOptions
        {
            ConnectionMode = ConnectionMode.Gateway,
            UseSystemTextJsonSerializerWithOptions = LinkDatabase.JsonOptions,
            CustomHandlers = { new Answer(answer) },
        });

    // Below the database client, so that its own retries are part of the test.
    private sealed class Throttle(string code, int times) : DelegatingHandler(
        new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator })
    {
        private int _attempts;

        public int Attempts => _attempts;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith(code) || Interlocked.Increment(ref _attempts) > times)
            {
                return base.SendAsync(request, cancellationToken);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                RequestMessage = request,
                Content = JsonContent.Create(new { code = "429", message = "Request rate is large" }),
                Headers = { { "x-ms-retry-after-ms", "150" } },
            });
        }
    }

    private sealed class Answer(Func<RequestMessage, Func<Task<ResponseMessage>>, Task<ResponseMessage>> answer) : RequestHandler
    {
        public override Task<ResponseMessage> SendAsync(RequestMessage request, CancellationToken cancellationToken) =>
            answer(request, () => base.SendAsync(request, cancellationToken));
    }
}
