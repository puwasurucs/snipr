using System.Net;
using Xunit;

namespace Snipr.Tests;

public class HealthEndpointTests(SniprFixture snipr)
{
    [Theory]
    [InlineData("/health")]
    [InlineData("/alive")]
    public async Task Should_ExposeProbes_When_RunningInProduction(string path)
    {
        using var redirect = await snipr.Redirect.GetAsync(path, TestContext.Current.CancellationToken);
        using var links = await snipr.Links.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, redirect.StatusCode);
        Assert.Equal(HttpStatusCode.OK, links.StatusCode);
    }
}
