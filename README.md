# Snipr

[![CI](https://github.com/puwasurucs/snipr/actions/workflows/ci.yml/badge.svg)](https://github.com/puwasurucs/snipr/actions/workflows/ci.yml)

A URL shortener built to learn system design and cloud architecture, designed as if it were a real production system: 100 million new links a month, 100 reads per write, 99.99% available redirects.

**Status:** phase 5 is complete, and nothing runs in Azure yet. Links can be created and followed locally, with aliases, expiry and safe retries, and each link has click statistics per day. Failures of every dependency have been tested, and a dashboard shows them. A small web app does both. The Azure infrastructure and the release workflow are written but never used.

## Read the design

- [Architecture](docs/architecture.md): requirements, capacity, API, data model, failure modes
- [Decision records](docs/adr/README.md): what was chosen, what was rejected, and why
- [Deployment](docs/deployment.md): create it in Azure, release, go back and delete it
- [Roadmap](docs/roadmap.md): from a local MVP to multi-region

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download), [Node.js 24](https://nodejs.org/) and Docker. No Azure subscription is needed: Cosmos DB, Event Hubs and Blob Storage run as emulators. Starting the app or the tests accepts the [license terms of the Event Hubs emulator](https://github.com/Azure/azure-event-hubs-emulator-installer/blob/main/EMULATOR_EULA.md).

```bash
dotnet run --project src/Snipr.AppHost
```

The first start takes longer while Aspire and the emulator are downloaded. The output links to a dashboard with logs, traces and health for each service. A second one, at <http://localhost:5104>, shows whether redirects meet their targets, and what is wrong when they do not.

Open the web app at <http://localhost:5100>, or use the API. Create a link, then open the `shortUrl` from the response:

```bash
curl -X POST http://localhost:5102/api/links -H "Content-Type: application/json" -d '{"url":"https://example.com","alias":"hello"}'
```

Follow the link a few times, then read its statistics. Clicks appear after about a minute:

```bash
curl http://localhost:5102/api/links/hello/stats
```

Run the tests. The .NET tests start their own emulators, and the browser tests need Chrome:

```bash
dotnet test
cd src/Snipr.Web && npm ci && npm test
```

With the app running, this test goes through all the services, from creating a link to seeing its click:

```bash
SNIPR_URL=http://localhost:5100 npm test
```

Build the container images, with the web app inside the Links image. This creates `snipr-redirect`, `snipr-links` and `snipr-analytics` in the local Docker:

```bash
(cd src/Snipr.Web && npm ci && npm run build:links)
for service in Redirect Links Analytics; do dotnet publish src/Snipr.$service -t:PublishContainer; done
```

## Layout

| Path | Contents |
|---|---|
| `src/Snipr.Redirect` | Resolves a code and redirects. The critical path |
| `src/Snipr.Links` | Creates links and serves statistics and the web app |
| `src/Snipr.Analytics` | Reads clicks from Event Hubs and saves daily totals |
| `src/Snipr.Web` | The web app, in React |
| `src/Snipr.Data` | The link and click models, and the database definition, shared by the services |
| `src/Snipr.ServiceDefaults` | Telemetry and health checks shared by the services |
| `src/Snipr.AppHost` | Starts everything locally with Aspire |
| `infra` | Bicep templates for Azure and the scripts that roll out a release |
| `tests` | Tests |

## License

[MIT](LICENSE)
