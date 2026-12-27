using Snipr.Data;
using Snipr.Redirect;
using Snipr.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddLinkDatabase();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<LinkReader>();

builder.AddAzureEventHubProducerClient(
    Click.HubName,
    settings =>
    {
        // Redirects work without Event Hubs, so its state must not decide whether a replica is ready.
        settings.DisableHealthChecks = true;
        // The SDK starts a trace for every event, which would cost more than the click it describes.
        settings.DisableTracing = true;
    });
builder.Services.AddSingleton<ClickPublisher>();
builder.Services.AddHostedService(services => services.GetRequiredService<ClickPublisher>());

var app = builder.Build();
app.UseExceptionHandler();
app.MapDefaultEndpoints();

app.MapMethods("/{code}", [HttpMethods.Get, HttpMethods.Head], async (string code, LinkReader links, ClickPublisher clicks, HttpContext context) =>
{
    // Applies to every outcome: a cached 404 would hide a link created a moment later.
    context.Response.Headers.CacheControl = "no-store";

    if (!ShortCode.IsValid(code) || await links.FindAsync(code, context.RequestAborted) is not { } link)
    {
        return Results.NotFound();
    }

    if (!link.IsActive(DateTimeOffset.UtcNow))
    {
        return Results.StatusCode(StatusCodes.Status410Gone);
    }

    // HEAD comes from link checkers and previews, not from someone following the link.
    if (HttpMethods.IsGet(context.Request.Method))
    {
        clicks.Record(link.Id);
    }

    return Results.Redirect(link.Url);
});

app.Run();
