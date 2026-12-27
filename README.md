# Snipr

[![CI](https://github.com/puwasurucs/snipr/actions/workflows/ci.yml/badge.svg)](https://github.com/puwasurucs/snipr/actions/workflows/ci.yml)

A URL shortener built to learn system design and cloud architecture, designed as if it were a real production system: 100 million new links a month, 100 reads per write, 99.99% available redirects.

**Status:** phase 1. Links can be created and followed locally, with aliases, expiry and safe retries. There is no cache or analytics yet.

## Read the design

- [Architecture](docs/architecture.md): requirements, capacity, API, data model, failure modes
- [Decision records](docs/adr/README.md): what was chosen, what was rejected, and why
- [Roadmap](docs/roadmap.md): from a local MVP to multi-region

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Docker. No Azure subscription is needed: Cosmos DB runs as an emulator.

```bash
dotnet run --project src/Snipr.AppHost
```

The first start takes longer while Aspire and the emulator are downloaded. The output links to a dashboard with logs, traces and health for each service.

Create a link, then open the `shortUrl` from the response:

```bash
curl -X POST http://localhost:5102/api/links -H "Content-Type: application/json" -d '{"url":"https://example.com","alias":"hello"}'
```

Run the tests, which start their own emulator:

```bash
dotnet test
```

## Layout

| Path | Contents |
|---|---|
| `src/Snipr.Redirect` | Resolves a code and redirects. The critical path |
| `src/Snipr.Links` | Creates links and serves statistics |
| `src/Snipr.Data` | The link model and database definition both services share |
| `src/Snipr.ServiceDefaults` | Telemetry and health checks shared by the services |
| `src/Snipr.AppHost` | Starts everything locally with Aspire |
| `tests` | Tests |

The analytics worker is added in phase 3.

## License

[MIT](LICENSE)
