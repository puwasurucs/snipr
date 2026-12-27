# 0009: OpenTelemetry with sampling

**Status:** Accepted

## Problem

Know whether redirects meet their targets, and find out why when they do not, without telemetry costing more than the system it watches.

## Decision

**Instrument with OpenTelemetry**, and export to Application Insights in Azure and to the Aspire dashboard locally. Code depends on the open standard, so changing backend is a configuration change. The classic Application Insights SDK would tie the code to one vendor.

**Metrics for everything, traces for a sample.** Logging 1 KB for each of 10 billion monthly requests would cost about $29,900/month. Metrics are pre-aggregated, so they stay cheap and exact at any traffic level. Therefore:

- Targets and alerts use **metrics**, never sampled traces.
- Keep about 1% of successful redirect traces, and more on the low-volume Links service.
- No log line per successful redirect.
- Short codes never become a metric label. Millions of distinct values would create millions of time series.

**What to watch:**

| Signal | Why |
|---|---|
| Redirect success rate and p95 | The two promises made to users |
| Cosmos DB RU/s and 429s | The capacity limit |
| Normalised RU use per partition, highest against the rest | One high partition is a popular link, which no cache absorbs; all high means too few RU/s |
| Clicks dropped; worker backlog | Analytics fails quietly, so it needs its own signal |

Alert on how fast the monthly error budget (4.3 minutes) is being used, not on single errors.

## Trade-off

A sampled trace may not exist for a specific failed request. Keeping all errors regardless of sampling requires deciding after the request ends, which needs a collector. Add one when a missing trace first costs us time.
