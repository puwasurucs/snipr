# 0009: OpenTelemetry with sampling

**Status:** Accepted

## Problem

Know whether redirects meet their targets, and find out why when they do not, without telemetry costing more than the system it watches.

## Decision

**Instrument with OpenTelemetry**, and export to Azure Monitor in Azure. Locally, traces and logs go to the Aspire dashboard and metrics to Prometheus. Code depends on the open standard, so changing backend is a configuration change. The classic Application Insights SDK would tie the code to one vendor.

**Metrics for everything, traces for a sample.** Logging 1 KB for each of 10 billion monthly requests would cost about $29,900/month. Metrics are pre-aggregated, so they stay cheap and exact at any traffic level. Therefore:

- Targets and alerts use **metrics**, never sampled traces.
- Keep 1% of redirect traces and 10% on the low-volume Links service. The rates are in each service's `appsettings.json`, so that a deployment without extra settings does not trace everything. Locally, Aspire overrides them and keeps every trace.
- No log line per redirect, whether it worked or the database was down. A database outage fails every redirect, and a stack trace for each measured about 800 bytes. The metrics count these failures by status. An unexpected error, which means a bug, is always logged.
- Short codes never become a metric label. Millions of distinct values would create millions of time series.

**What to watch:**

| Signal | Why |
|---|---|
| Redirect success rate and p95 | The two promises made to users |
| Cosmos DB RU/s, time and failures, per container | The capacity limit, and whether the database is what makes redirects slow |
| Normalised RU use per partition, highest against the rest | One high partition is a popular link, which no cache absorbs; all high means too few RU/s. Azure measures this, the emulator does not |
| Clicks lost; age of the oldest unsaved click | Analytics fails quietly, so it needs its own signal. No value at all means that no worker is running |
| Worker errors | The age covers only clicks that were read. A worker that cannot read reports no delay, but it does report errors |

**The dashboard is a Grafana file in the repository** (`observability/snipr.json`), with Prometheus behind it. The Aspire dashboard shows one metric at a time and cannot calculate a success rate. Azure Monitor stores OpenTelemetry metrics in a form that is queried in the same language, and shows Grafana dashboards in the portal at no extra cost, but the queries must be rewritten (see below). Locally this adds two containers. Nothing waits for them.

**In Azure, a small collector stands between the services and Azure Monitor.** Azure Monitor only accepts OpenTelemetry metrics from a sender that signs in with an identity, which the exporter in our services cannot do. The agent built into Container Apps handles only logs and traces. The collector is the standard OpenTelemetry one, configured in `infra/collector.yaml`. If it is down, telemetry is lost and nothing else happens. Sending metrics through a collector was still in preview in December 2026.

**Every replica needs its own ID in the metrics** (`service.instance.id`). Without it, all replicas write to the same time series and overwrite each other's counters. Aspire sets the ID locally; in Azure it is the name of the replica.

**The Cosmos DB client's own metrics are not used**, because they are only public in its preview package. A small handler measures each call instead. It cannot see a 429 that the client solved by retrying; Azure's own metrics count those.

Alert on how fast the monthly error budget (4.3 minutes) is being used, not on single errors.

## Trade-off

A sampled trace may not exist for a specific failed request. Keeping all errors regardless of sampling requires deciding after the request ends. The collector can do that, but only if all spans of a request reach the same one. Set it up when a missing trace first costs us time.

Prometheus measures an increase from the first value it receives, so a new time series loses that value. An error status is a new series the first time it happens, and that value holds up to a minute of errors. The success rate therefore counts new series in full, and our own error counters start at zero. The graphs do not correct for it. **In Azure, the dashboard shows nothing until its queries are rewritten.** Azure Monitor [keeps the original names](https://learn.microsoft.com/azure/azure-monitor/metrics/prometheus-opentelemetry-best-practices), such as `http.server.request.duration` and the label `service.name`, where our Prometheus has `http_server_request_duration_seconds_bucket` and `job`. Do this in the first deployment, against real data. Our counters are cumulative, which the dashboard needs. The ready-made charts in Application Insights expect increases instead, so they may stay empty.

Requests that take longer than 1 second fall into a range that ends at 2.5 seconds, so times above the limit are only estimates.

Sources: [OpenTelemetry in Azure Monitor](https://learn.microsoft.com/azure/azure-monitor/containers/opentelemetry-options), [Grafana in Azure Monitor](https://learn.microsoft.com/azure/azure-monitor/visualize/visualize-grafana-overview), [Prometheus and OpenTelemetry](https://prometheus.io/docs/guides/opentelemetry/)
