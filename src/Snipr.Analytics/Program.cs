using Snipr.Analytics;
using Snipr.Data;
using Snipr.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddLinkDatabase();

// Every replica shares these, so failing readiness when one is down would remove all replicas and fix nothing.
builder.AddAzureBlobServiceClient("blobs", settings => settings.DisableHealthChecks = true);
builder.AddAzureEventProcessorClient(Click.HubName, settings =>
{
    settings.DisableHealthChecks = true;
    settings.DisableTracing = true;
});
builder.Services.AddSingleton<DailyTotals>();
builder.Services.AddHostedService<ClickCounter>();

var app = builder.Build();
app.MapDefaultEndpoints();
app.Run();
