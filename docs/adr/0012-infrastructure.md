# 0012: Infrastructure in two templates, without keys

**Status:** Accepted. Compiled and linted, but **never deployed**.

## Problem

Describe everything Snipr needs in Azure so that it can be created, changed and deleted repeatably, with no stored credential and at the lowest cost that still survives the loss of a zone.

## Decision

**Two templates, because they change for different reasons.**

| Template | Contains | Runs |
|---|---|---|
| [`main.bicep`](../../infra/main.bicep) and [`platform.bicep`](../../infra/platform.bicep) | Budget, network, database, stream, storage, registry, monitoring, identities and their roles | Rarely |
| [`apps.bicep`](../../infra/apps.bicep) | The three services and the telemetry collector | Every release |

An app cannot start before its image is in the registry, and the registry must exist before an image can be pushed, so one template could not do both. The split also means that a release never touches the database and needs no permission to hand out roles.

**No keys anywhere.** Each service has its own identity, and keys are switched off in Cosmos DB, Event Hubs, Blob Storage and the registry. Each identity can only do what its service does:

| Service | May |
|---|---|
| Redirect | Read `links`; send clicks |
| Links | Read and write `links` and `idempotency`; read `clicks` |
| Analytics | Receive clicks; read and write `clicks` and its positions |
| Collector | Send telemetry |
| GitHub, for releases | Push images, replace the apps and read the settings of the group |

So a flaw in Redirect, the most exposed service, cannot change where a link leads. The identities are user-assigned: a system-assigned one only exists once the app does, which is too late to give it permission to fetch its image.

**The database definition is shared, not copied.** The templates read [`data.json`](../../infra/data.json). A test compares it with `LinkDatabase.cs` and prints the right content when they differ.

**The budget comes first and covers the whole subscription.** Container Apps and Azure Monitor put a load balancer, IP addresses and other parts in resource groups of their own, which a budget on our group would miss. A budget only sends e-mail; it stops nothing.

**One command deletes everything:** `az group delete --name snipr`. The groups Azure created go with it. Only the budget stays, and it is free. Azure keeps the deleted log workspace for 14 days, so creating everything again within that time brings the old logs back. Do not delete a single identity: its role assignments stay behind and block the next deployment until they are deleted too.

## Smallest sizes that keep the design

- **Redirect has three replicas; the others start with one.** Losing Links or the worker briefly, while a replica starts in another zone, is acceptable. Losing redirects is not.
- **Each container of the database has the smallest autoscale maximum**, 1,000 RU/s, and idles at 100. The account uses the permanent free tier, which covers the first 1,000 RU/s and 25 GB. That is everything while traffic is low, and saves about $26 a month then.
- **Event Hubs has one throughput unit and does not grow by itself.** Automatic growth never shrinks again. One unit takes 1,000 clicks a second; more are dropped and counted.
- **Clicks are kept for 7 days**, the longest Standard allows and at no extra charge. The worker can be down that long.
- **Log Analytics stops at 0.3 GB a day**, so a logging mistake costs at most about $12 a month. After that, logs and traces are missing until the next day; metrics are not affected.

The scaling thresholds are guesses until the load test in phase 7.

## Region: Sweden Central

It ties for the lowest price among the 40 regions with availability zones, and offers every service we need. Distance to the users matters more than the small differences in price, so choose again if most of them turn out to be far from Europe. Moving later means creating everything again and copying the data.

List prices from December 2026, in US dollars a month, without tax and with the free database tier:

| Region | Quiet | Always active | Busy |
|---|---|---|---|
| **Sweden Central** | **88** | **167** | **366** |
| North Europe, Germany West Central, Poland Central | 88 | 167 | 365 to 366 |
| East US, West US 3 | 88 | 167 | 363 |
| Central India | 88 | 167 | 392 |
| France Central | 88 | 167 | 409 |
| West Europe, UK South, Italy North, Spain Central | 100 | 213 | 411 to 415 |

- **Quiet:** hardly any traffic, and Azure charges the replicas its lower idle rate.
- **Always active:** the same, but the replicas never count as idle, for example because they keep sending telemetry.
- **Busy:** the database at its maximum all month, 30 million requests and the most logs the daily limit allows, without extra replicas.

Outgoing data, stored data and the charge per event are not included.

Austria East, Belgium Central, Denmark East, India South Central and Qatar Central have no Azure Monitor workspace. Israel Central and UAE North are [excluded from OpenTelemetry ingestion](https://learn.microsoft.com/azure/azure-monitor/containers/kubernetes-open-protocol#limitations), at least for Kubernetes.

## Rejected

| Option | Why not |
|---|---|
| **GitHub's free registry** for the images | A replica can only start if the image can be fetched, so scaling out during a peak would depend on GitHub. Azure's Basic tier costs about $5 a month and accepts a managed identity |
| **Private endpoints** for the data services | Each has a monthly charge, and they need DNS zones. The data services are reachable from the internet, but only accept our identities. Reconsider in phase 7, together with Private Link for Front Door |
| **The OpenTelemetry agent built into Container Apps** | It cannot send metrics to Azure Monitor, and our targets are measured with metrics. See [ADR 0009](0009-observability.md) |
| **Azure Verified Modules** | Well tested, but they hide the settings this project exists to learn |
| **Letting Aspire generate the templates** | Less to write, but it would tie the deployment to the local setup, and hide the same settings |

## What compiling does not prove

A compiler checks names and types. The first deployment must still show that:

- the region has capacity, and every combination of settings is accepted
- the roles are sufficient, and scaling on the backlog works with an identity
- telemetry arrives; the dashboard's queries must be rewritten for it, see [ADR 0009](0009-observability.md)

What could be tested without Azure was. The three images and the collector ran against a fake identity service: each asked for a token with its own identity for the right services, and logs, metrics and traces left the collector signed in.

Sources: [zone redundancy](https://learn.microsoft.com/azure/reliability/reliability-container-apps), [network](https://learn.microsoft.com/azure/container-apps/custom-virtual-networks), [scaling with an identity](https://learn.microsoft.com/azure/container-apps/scale-app), [free tier](https://learn.microsoft.com/azure/cosmos-db/free-tier), [prices](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), [Cosmos DB roles](https://learn.microsoft.com/azure/cosmos-db/reference-data-plane-security)
