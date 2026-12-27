using Snipr.Data;
using Snipr.Redirect;
using Snipr.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddLinkDatabase();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<LinkReader>();

var app = builder.Build();
app.UseExceptionHandler();
app.MapDefaultEndpoints();

app.MapMethods("/{code}", [HttpMethods.Get, HttpMethods.Head], async (string code, LinkReader links, HttpContext context) =>
{
    // Applies to every outcome: a cached 404 would hide a link created a moment later.
    context.Response.Headers.CacheControl = "no-store";

    if (!ShortCode.IsValid(code) || await links.FindAsync(code, context.RequestAborted) is not { } link)
    {
        return Results.NotFound();
    }

    return link.IsActive(DateTimeOffset.UtcNow)
        ? Results.Redirect(link.Url)
        : Results.StatusCode(StatusCodes.Status410Gone);
});

app.Run();
