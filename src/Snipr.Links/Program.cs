using System.Globalization;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Snipr.Data;
using Snipr.Links;
using Snipr.ServiceDefaults;

const string CreationLimit = "creation";
const int CodeLength = 8;
const int MaxIdempotencyKeyLength = 128;

// A create makes several calls to the database. The web app stops waiting after 10 seconds.
var requestTimeout = TimeSpan.FromSeconds(5);

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddLinkDatabase();
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 16 * 1024);

var publicBaseUrl = builder.Configuration.GetValue<Uri>("PublicBaseUrl")
    ?? throw new InvalidOperationException("PublicBaseUrl is not configured.");
var createsPerMinute = builder.Configuration.GetValue("CreatesPerMinute", 30);

builder.Services.AddProblemDetails();
builder.Services.AddRequestTimeouts(options => options.DefaultPolicy = new()
{
    Timeout = requestTimeout,
    TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable,
});
// The default in Development is to throw, which the exception handler would report as a 500.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddSingleton<GenerateCode>(() => RandomNumberGenerator.GetString(
    "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz", CodeLength));
builder.Services.AddSingleton<LinkCreator>();
builder.Services.AddSingleton<LinkReader>();
builder.Services.AddSingleton<LinkStatistics>();
builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        return ValueTask.CompletedTask;
    };

    // Counts per replica, so the effective limit is this times the replica count. Behind a proxy, the address is only
    // the client's own if ASPNETCORE_FORWARDEDHEADERS_ENABLED is set.
    limiter.AddPolicy(CreationLimit, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = createsPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();
app.UseExceptionHandler(new ExceptionHandlerOptions { StatusCodeSelector = LinkDatabase.StatusCodeFor });
app.UseStatusCodePages();
app.UseRequestTimeouts();
app.UseRateLimiter();
app.MapDefaultEndpoints();
app.MapWebApp(publicBaseUrl);

app.MapPost("/api/links", async (
    CreateLinkRequest request,
    [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
    LinkCreator creator,
    CancellationToken cancellationToken) =>
{
    var isValid = request.TryValidate(publicBaseUrl, DateTimeOffset.UtcNow, out var newLink, out var errors);
    if (idempotencyKey is { Length: 0 or > MaxIdempotencyKeyLength })
    {
        errors["Idempotency-Key"] = [$"Must be 1 to {MaxIdempotencyKeyLength} characters."];
        isValid = false;
    }

    if (!isValid)
    {
        return Results.ValidationProblem(errors);
    }

    // WaitAsync, because the database client does not look at the token while it is still connecting. An abandoned
    // create may yet succeed, which a retry with the same key then finds.
    var result = await creator.CreateAsync(newLink!, idempotencyKey, cancellationToken).WaitAsync(cancellationToken);
    switch (result.Status)
    {
        case CreateStatus.AliasTaken:
            return Results.Problem("This alias is already taken.", statusCode: StatusCodes.Status409Conflict);
        case CreateStatus.KeyUsedForAnotherRequest:
            return Results.Problem(
                "This Idempotency-Key was already used with a different request.",
                statusCode: StatusCodes.Status422UnprocessableEntity);
        default:
            var link = result.Link!;
            var shortUrl = new Uri(publicBaseUrl, link.Id);
            return Results.Created(shortUrl, new { code = link.Id, shortUrl, link.Url, link.ExpiresAt });
    }
}).RequireRateLimiting(CreationLimit);

// Also answers for an expired or disabled link: it no longer redirects, but its clicks still happened.
app.MapGet("/api/links/{code}/stats", async (string code, LinkReader links, LinkStatistics statistics, CancellationToken cancellationToken) =>
    ShortCode.IsValid(code) && await links.FindAsync(code, cancellationToken) is { } link
        ? Results.Ok(await statistics.GetAsync(link, DateTimeOffset.UtcNow, cancellationToken).WaitAsync(cancellationToken))
        : Results.NotFound());

app.Run();
