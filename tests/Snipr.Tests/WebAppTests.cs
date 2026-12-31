using System.Net;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace Snipr.Tests;

public sealed class WebAppTests(SniprFixture snipr) : IDisposable
{
    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("snipr-web-");

    [Theory]
    [InlineData("/")]
    [InlineData("/clicks?code=launch")]
    public async Task Should_ServePageWithPublicAddress_When_WebAppIsIncluded(string path)
    {
        await File.WriteAllTextAsync(
            Path.Combine(_webRoot.FullName, "index.html"),
            """<meta name="public-base-url" content="%VITE_PUBLIC_BASE_URL%" />""",
            TestContext.Current.CancellationToken);
        await using var links = snipr.CreateLinksService().WithWebHostBuilder(host => host.UseWebRoot(_webRoot.FullName));

        using var response = await links.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.Equal(
            """<meta name="public-base-url" content="https://snipr.test/" />""",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_AnswerNotFound_When_PageDoesNotExist()
    {
        await File.WriteAllTextAsync(Path.Combine(_webRoot.FullName, "index.html"), "page", TestContext.Current.CancellationToken);
        await using var links = snipr.CreateLinksService().WithWebHostBuilder(host => host.UseWebRoot(_webRoot.FullName));

        using var response = await links.CreateClient().GetAsync("/api/unknown", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public void Dispose() => _webRoot.Delete(recursive: true);
}
