using System.Net;

namespace Snipr.Links;

public static class WebApp
{
    private const string PublicAddressPlaceholder = "%VITE_PUBLIC_BASE_URL%";

    public static void MapWebApp(this WebApplication app, Uri publicBaseUrl)
    {
        var file = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
        if (!file.Exists)
        {
            // Normal in local development, where Vite serves the page. Publishing without it fails.
            return;
        }

        using var reader = new StreamReader(file.CreateReadStream());
        // Filled in here and not when the page is built, so that one image works in every environment.
        var page = reader.ReadToEnd().Replace(PublicAddressPlaceholder, WebUtility.HtmlEncode(publicBaseUrl.AbsoluteUri));

        app.MapStaticAssets();
        foreach (var path in new[] { "/", "/clicks" })
        {
            app.MapMethods(path, [HttpMethods.Get, HttpMethods.Head], (HttpResponse response) =>
            {
                // A browser that kept an old page would ask for scripts that the next release no longer has.
                response.Headers.CacheControl = "no-cache";
                return Results.Content(page, "text/html; charset=utf-8");
            });
        }
    }
}
