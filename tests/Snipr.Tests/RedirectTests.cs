using System.Net;
using Snipr.Data;
using Xunit;

namespace Snipr.Tests;

public class RedirectTests(SniprFixture snipr)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Should_RedirectWithoutCaching_When_LinkIsActive(string method)
    {
        var code = await StoreLinkAsync(expiresAt: Now.AddHours(1));

        using var request = new HttpRequestMessage(new HttpMethod(method), $"/{code}");
        using var response = await snipr.Redirect.SendAsync(request, CancellationToken);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("https://example.com/target", response.Headers.Location?.OriginalString);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Should_ReturnGone_When_LinkHasExpired()
    {
        var code = await StoreLinkAsync(expiresAt: Now.AddSeconds(-1));

        Assert.Equal(HttpStatusCode.Gone, await GetStatusAsync(code));
    }

    [Fact]
    public async Task Should_ReturnGone_When_LinkIsDisabled()
    {
        var code = await StoreLinkAsync(disabled: true);

        Assert.Equal(HttpStatusCode.Gone, await GetStatusAsync(code));
    }

    [Theory]
    [InlineData("unknown1")]
    [InlineData("abc")]
    [InlineData("favicon.ico")]
    [InlineData("a%2Fb%2Fc")]
    public async Task Should_ReturnNotFound_When_CodeIsUnknownOrMalformed(string code)
    {
        using var response = await snipr.Redirect.GetAsync($"/{code}", CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Should_TreatCodesAsCaseSensitive()
    {
        var code = await StoreLinkAsync(prefix: "Case");

        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(code.ToUpperInvariant()));
    }

    private async Task<HttpStatusCode> GetStatusAsync(string code)
    {
        using var response = await snipr.Redirect.GetAsync($"/{code}", CancellationToken);
        return response.StatusCode;
    }

    private async Task<string> StoreLinkAsync(DateTimeOffset? expiresAt = null, bool disabled = false, string prefix = "test")
    {
        var link = new Link
        {
            Id = prefix + Guid.NewGuid().ToString("N")[..12],
            Url = "https://example.com/target",
            CreationId = "test",
            CreatedAt = Now,
            ExpiresAt = expiresAt,
            Disabled = disabled,
        };
        await snipr.LinksContainer.CreateItemAsync(link, cancellationToken: CancellationToken);
        return link.Id;
    }
}
