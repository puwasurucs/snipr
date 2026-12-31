# Decision records

Each record states the problem, the options, the choice and what would make us change it.

| # | Decision | Status |
|---|---|---|
| [0001](0001-workloads-and-compute.md) | Three workloads on Azure Container Apps | Accepted |
| [0002](0002-data-store.md) | Cosmos DB, keyed by short code, one write region | Accepted |
| [0003](0003-short-code-generation.md) | Short codes: 8 random characters | Accepted |
| [0004](0004-caching.md) | No cache | Accepted |
| [0005](0005-redirect-status-code.md) | 302, not 301 | Accepted |
| [0006](0006-click-analytics.md) | Event Hubs and idempotent counters | Accepted |
| [0007](0007-edge-and-abuse-protection.md) | Front Door Premium and layered limits | Accepted |
| [0008](0008-platform-and-delivery.md) | .NET 10, Aspire, Bicep, GitHub Actions | Accepted |
| [0009](0009-observability.md) | OpenTelemetry with sampling | Accepted |
| [0010](0010-web-ui.md) | A static React app on its own hostname | Accepted |
| [0011](0011-timeouts.md) | One time limit per request, no circuit breaker | Accepted |
| [0012](0012-infrastructure.md) | Infrastructure in two templates, without keys | Accepted |

"Accepted" means it is the working design. All of it is open to challenge in review.
