using System.Diagnostics.CodeAnalysis;
using Snipr.Data;

namespace Snipr.Links;

public sealed record CreateLinkRequest(string? Url, string? Alias, DateTimeOffset? ExpiresAt)
{
    public const int MaxUrlLength = 2048;
    public const int MaxLifetimeYears = 10;

    // Matched without regard to case, because routing is: "/Health" also reaches the health endpoint.
    private static readonly HashSet<string> ReservedAliases = new(StringComparer.OrdinalIgnoreCase) { "health", "alive" };

    public bool TryValidate(
        Uri publicBaseUrl,
        DateTimeOffset now,
        [NotNullWhen(true)] out NewLink? link,
        out Dictionary<string, string[]> errors)
    {
        errors = [];

        if (!TryNormalizeUrl(publicBaseUrl, out var url, out var urlError))
        {
            errors["url"] = [urlError];
        }

        if (Alias is not null && !ShortCode.IsValid(Alias))
        {
            errors["alias"] = [$"Use {ShortCode.MinLength} to {ShortCode.MaxLength} letters, digits, '-' or '_'."];
        }
        else if (Alias is not null && ReservedAliases.Contains(Alias))
        {
            errors["alias"] = ["This alias is reserved."];
        }

        if (ExpiresAt <= now)
        {
            errors["expiresAt"] = ["Must be in the future."];
        }
        else if (ExpiresAt > now.AddYears(MaxLifetimeYears))
        {
            errors["expiresAt"] = [$"Must be within {MaxLifetimeYears} years."];
        }

        link = errors.Count == 0 ? new NewLink(url!, Alias, ExpiresAt?.ToUniversalTime()) : null;
        return link is not null;
    }

    private bool TryNormalizeUrl(
        Uri publicBaseUrl,
        [NotNullWhen(true)] out string? url,
        [NotNullWhen(false)] out string? error)
    {
        url = null;
        error = null;

        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            error = "Must be a full link that starts with http:// or https://.";
        }
        else if (uri.UserInfo.Length > 0)
        {
            error = "Must not contain a user name or password.";
        }
        else if (string.Equals(uri.IdnHost.TrimEnd('.'), publicBaseUrl.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            error = "Must not point to this service.";
        }
        else
        {
            // Stored as ASCII because it is sent back in a Location header, which cannot carry other characters.
            url = new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri;
            if (url.Length > MaxUrlLength)
            {
                url = null;
                error = $"Must be at most {MaxUrlLength} characters.";
            }
        }

        return url is not null;
    }
}
