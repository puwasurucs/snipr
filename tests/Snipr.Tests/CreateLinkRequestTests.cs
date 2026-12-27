using Snipr.Links;
using Xunit;

namespace Snipr.Tests;

public class CreateLinkRequestTests
{
    private static readonly Uri PublicBaseUrl = new("https://snipr.test");
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("https://example.com/a?b=c#d", "https://example.com/a?b=c#d")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("https://example.com/räksmörgås", "https://example.com/r%C3%A4ksm%C3%B6rg%C3%A5s")]
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example/")]
    [InlineData("https://[::1]:8080/a", "https://[::1]:8080/a")]
    [InlineData("https://example.com/a%0D%0AX-Injected:1", "https://example.com/a%0D%0AX-Injected:1")]
    public void Should_StoreUrlAsAscii_When_UrlIsValid(string url, string expected)
    {
        var isValid = Request(url).TryValidate(PublicBaseUrl, Now, out var link, out _);

        Assert.True(isValid);
        Assert.Equal(expected, link!.Url);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/relative")]
    [InlineData("example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("https://user@example.com")]
    [InlineData("https://snipr.test/abcd")]
    [InlineData("https://SNIPR.test./abcd")]
    public void Should_RejectUrl(string? url) => AssertError("url", Request(url));

    [Fact]
    public void Should_RejectUrl_When_TooLong()
    {
        const string prefix = "https://example.com/";
        var longest = prefix + new string('a', CreateLinkRequest.MaxUrlLength - prefix.Length);

        Assert.True(Request(longest).TryValidate(PublicBaseUrl, Now, out _, out _));
        AssertError("url", Request(longest + "a"));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("a/bcd")]
    [InlineData("a bcd")]
    [InlineData("räka")]
    [InlineData("a2345678901234567890123456789012x")]
    [InlineData("health")]
    [InlineData("ALIVE")]
    public void Should_RejectAlias(string alias) => AssertError("alias", Request() with { Alias = alias });

    [Theory]
    [InlineData("abcd")]
    [InlineData("a2345678901234567890123456789012")]
    [InlineData("My_link-1")]
    public void Should_AcceptAlias(string alias) =>
        Assert.True((Request() with { Alias = alias }).TryValidate(PublicBaseUrl, Now, out _, out _));

    [Fact]
    public void Should_LimitExpiry()
    {
        var latest = Now.AddYears(CreateLinkRequest.MaxLifetimeYears);

        Assert.True((Request() with { ExpiresAt = latest }).TryValidate(PublicBaseUrl, Now, out _, out _));
        AssertError("expiresAt", Request() with { ExpiresAt = Now });
        AssertError("expiresAt", Request() with { ExpiresAt = latest.AddSeconds(1) });
    }

    private static CreateLinkRequest Request(string? url = "https://example.com") => new(url, null, null);

    private static void AssertError(string field, CreateLinkRequest request)
    {
        Assert.False(request.TryValidate(PublicBaseUrl, Now, out var link, out var errors));
        Assert.Null(link);
        Assert.Equal(field, Assert.Single(errors).Key);
    }
}
