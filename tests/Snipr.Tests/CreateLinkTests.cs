using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Azure.Cosmos;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class CreateLinkTests(SniprFixture snipr)
{
    private const string Url = "https://example.com/a?b=c";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Should_CreateRedirectableLink_When_OnlyUrlIsGiven()
    {
        using var response = await PostAsync(new { url = Url });
        var created = await ReadAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches("^[A-Za-z0-9]{8}$", created.Code);
        Assert.Equal($"https://snipr.test/{created.Code}", created.ShortUrl);
        Assert.Equal(created.ShortUrl, response.Headers.Location?.OriginalString);

        using var redirect = await snipr.Redirect.GetAsync($"/{created.Code}", CancellationToken);
        Assert.Equal(Url, redirect.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_ReturnConflictAndKeepFirstLink_When_AliasIsTaken()
    {
        var alias = NewAlias();
        using var first = await PostAsync(new { url = Url, alias });
        using var second = await PostAsync(new { url = "https://example.org/other", alias });

        Assert.Equal(alias, (await ReadAsync(first)).Code);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(Url, (await StoredAsync(alias)).Url);
    }

    [Fact]
    public async Task Should_LetExactlyOneSucceed_When_AliasIsClaimedConcurrently()
    {
        var alias = NewAlias();
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => PostAsync(new { url = $"{Url}{i}", alias })));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_ReturnSameLink_When_CreateIsRetriedWithSameKey(bool withAlias)
    {
        var key = Guid.NewGuid().ToString();
        var body = new { url = Url, alias = withAlias ? NewAlias() : null };
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(body, key)));
        using var later = await PostAsync(body, key);

        var links = await Task.WhenAll(responses.Append(later).Select(ReadAsync));

        Assert.All(responses.Append(later), response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Single(links.Distinct());
    }

    [Fact]
    public async Task Should_FinishTheSameCreate_When_FirstAttemptStoppedBeforeTheLinkWasStored()
    {
        var key = Guid.NewGuid().ToString();
        using var first = await PostAsync(new { url = Url }, key);
        var code = (await ReadAsync(first)).Code;
        await snipr.LinksContainer.DeleteItemAsync<Link>(code, new PartitionKey(code), cancellationToken: CancellationToken);

        using var retry = await PostAsync(new { url = Url }, key);

        Assert.Equal(code, (await ReadAsync(retry)).Code);
        Assert.Equal(Url, (await StoredAsync(code)).Url);
    }

    [Fact]
    public async Task Should_Reject_When_KeyIsReusedForAnotherRequest()
    {
        var key = Guid.NewGuid().ToString();
        using var first = await PostAsync(new { url = Url }, key);
        using var second = await PostAsync(new { url = "https://example.org/other" }, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_TryAnotherCode_When_GeneratedCodeIsTaken(bool withKey)
    {
        var (taken, free) = (NewAlias(), NewAlias());
        using var _ = await PostAsync(new { url = "https://example.org/other", alias = taken });
        var codes = new Queue<string>([taken, free]);
        await using var service = snipr.CreateLinksService(codes.Dequeue);
        using var client = service.CreateClient();
        var key = withKey ? Guid.NewGuid().ToString() : null;

        using var created = await PostAsync(new { url = Url }, key, client);

        Assert.Equal(free, (await ReadAsync(created)).Code);
        Assert.Equal("https://example.org/other", (await StoredAsync(taken)).Url);
        if (withKey)
        {
            using var retry = await PostAsync(new { url = Url }, key);
            Assert.Equal(free, (await ReadAsync(retry)).Code);
        }
    }

    [Fact]
    public async Task Should_ReturnSameLink_When_ConcurrentRetriesFindTheirCodeTaken()
    {
        const int requests = 4;
        var taken = NewAlias();
        using var _ = await PostAsync(new { url = "https://example.org/other", alias = taken });
        var generated = 0;
        await using var service = snipr.CreateLinksService(
            () => Interlocked.Increment(ref generated) <= requests ? taken : NewAlias());
        using var client = service.CreateClient();
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, requests).Select(_ => PostAsync(new { url = Url }, key, client)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Single((await Task.WhenAll(responses.Select(ReadAsync))).Distinct());
    }

    [Fact]
    public async Task Should_Fail_When_NoFreeCodeIsFound()
    {
        var taken = NewAlias();
        using var _ = await PostAsync(new { url = Url, alias = taken });
        await using var service = snipr.CreateLinksService(() => taken);
        using var client = service.CreateClient();

        using var response = await PostAsync(new { url = Url }, client: client);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Should_KeepCodeReservedAfterExpiry_When_ExpiryIsGiven()
    {
        using var response = await PostAsync(new { url = Url, expiresAt = DateTimeOffset.UtcNow.AddDays(1) });
        var link = await StoredAsync((await ReadAsync(response)).Code);

        Assert.InRange(link.Ttl!.Value, 31 * 86_400 - 60, 31 * 86_400);
    }

    [Fact]
    public async Task Should_NeverDelete_When_NoExpiryIsGiven()
    {
        using var response = await PostAsync(new { url = Url });

        Assert.Null((await StoredAsync((await ReadAsync(response)).Code)).Ttl);
    }

    [Fact]
    public async Task Should_LimitCreates_When_ClientSendsTooMany()
    {
        await using var service = snipr.CreateLinksService(createsPerMinute: 1);
        using var client = service.CreateClient();

        using var first = await PostAsync(new { url = Url }, client: client);
        using var second = await PostAsync(new { url = Url }, client: client);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.NotNull(second.Headers.RetryAfter);
    }

    [Fact]
    public async Task Should_LimitEachClientAlone_When_RequestsComeThroughProxy()
    {
        await using var service = snipr.CreateLinksService(createsPerMinute: 1)
            .WithWebHostBuilder(host => host.UseSetting("FORWARDEDHEADERS_ENABLED", "true"));

        // The proxy adds the last address. The client can write any other, and must not get a new limit that way.
        var first = await CreateFromAsync("203.0.113.1");
        var pretending = await CreateFromAsync("198.51.100.7, 203.0.113.1");
        var other = await CreateFromAsync("203.0.113.2");

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.TooManyRequests, HttpStatusCode.Created], [first, pretending, other]);

        async Task<HttpStatusCode> CreateFromAsync(string forwardedFor)
        {
            using var client = service.CreateClient();
            client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
            using var response = await PostAsync(new { url = Url }, client: client);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Should_ReturnBadRequest_When_RequestIsInvalid()
    {
        using var invalidUrl = await PostAsync(new { url = "javascript:alert(1)" });
        using var longKey = await PostAsync(new { url = Url }, new string('k', 129));

        Assert.Equal(HttpStatusCode.BadRequest, invalidUrl.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, longKey.StatusCode);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Should_ReturnBadRequest_When_JsonIsMalformed(string environment)
    {
        await using var service = snipr.CreateLinksService().WithWebHostBuilder(host => host.UseEnvironment(environment));
        using var client = service.CreateClient();
        using var content = new StringContent("{bad", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/links", content, CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string NewAlias() => "alias-" + Guid.NewGuid().ToString("N")[..12];

    private async Task<HttpResponseMessage> PostAsync(object body, string? key = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/links") { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await (client ?? snipr.Links).SendAsync(request, CancellationToken);
    }

    private static async Task<CreatedLink> ReadAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<CreatedLink>(CancellationToken))!;

    private async Task<Link> StoredAsync(string code) =>
        await snipr.LinksContainer.ReadItemAsync<Link>(code, new PartitionKey(code), cancellationToken: CancellationToken);

    private sealed record CreatedLink(string Code, string ShortUrl, string Url);
}
