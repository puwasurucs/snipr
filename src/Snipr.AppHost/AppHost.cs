var builder = DistributedApplication.CreateBuilder(args);

builder.AddDotnetProject("redirect", "../Snipr.Redirect/Snipr.Redirect.csproj").WithHttpHealthCheck("/health");
builder.AddDotnetProject("links", "../Snipr.Links/Snipr.Links.csproj").WithHttpHealthCheck("/health");

builder.Build().Run();
