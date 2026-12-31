using Snipr.Data;
using Snipr.Redirect;
using Snipr.ServiceDefaults;

// Twenty times the p95 target. Longer would let requests pile up while the database is slow: see docs/adr/0011-timeouts.md.
var redirectTimeout = TimeSpan.FromSeconds(1);
var warmUpTimeout = TimeSpan.FromSeconds(10);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddLinkDatabase();
builder.Services.AddProblemDetails();
builder.Services.AddRequestTimeouts(options => options.DefaultPolicy = new()
{
    Timeout = redirectTimeout,
    TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable,
    // A timeout clears the headers that were already set.
    WriteTimeoutResponse = context =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    },
});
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
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = LinkDatabase.StatusCodeFor,
    // While the database is down every redirect fails, and a stack trace for each would cost more than it tells.
    // The metrics count them, and the sampled traces show the cause.
    SuppressDiagnosticsCallback = context => LinkDatabase.StatusCodeFor(context.Exception) == StatusCodes.Status503ServiceUnavailable,
});
app.UseRequestTimeouts();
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

// The first lookup in a new process takes longer than a redirect may, because it also connects to the database.
using (var timeout = new CancellationTokenSource(warmUpTimeout))
{
    try
    {
        await app.Services.GetRequiredService<LinkReader>().FindAsync("warm-up", timeout.Token);
    }
    catch (Exception exception)
    {
        // Starting anyway: a replica that stops here would be missing when the database comes back.
        app.Logger.LogWarning(exception, "Could not reach the database while starting");
    }
}

app.Run();
