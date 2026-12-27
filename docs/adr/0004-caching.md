# 0004: No cache

**Status:** Accepted on 2026-12-27. Replaces the earlier plan of an in-process cache followed by Redis.

## Problem

Serve 19,300 lookups/s at peak within 50 ms. Is a cache in front of Cosmos DB worth its cost?

## Options

| Option | For | Against |
|---|---|---|
| **No cache** | Nothing to operate, expire or keep consistent; a disabled link stops at once | One very popular link can exceed its partition; no redirects while the database is down |
| In-process cache | Absorbs popular links; no new service; popular links survive a short database outage | A disabled link keeps working for up to the cache lifetime; memory to bound |
| In-process cache, then Redis | New replicas start warm; scaling out does not multiply misses | A new service, its bill, and more ways to fail, such as Redis being slow rather than down |

## Decision

Every redirect reads Cosmos DB. There is no in-process cache and no Redis.

- **Latency does not require one.** In the [load test](../load-tests.md) a redirect took about 5 ms at the median, with an emulator on a laptop. A point read in Azure is also expected to fit well inside 50 ms, which phase 7 has to confirm.
- **The savings are small.** At a 90% hit rate a cache avoids about $180/month of reads at the design target, or about $300 if the autoscale maximum is lowered too. A zone-redundant Redis costs a similar amount to the first figure.
- **The database is already sized for the total read load** ([0002](0002-data-store.md)). That assumes evenly spread reads and leaves about 3% spare at peak, so it does not cover a popular link: see the first risk below.

## Accepted risks

The load test ran at 300 to 600 requests/s, against a design peak of 19,300. It does not show that these risks are small.

- **A popular link can fail, and affect others.** All reads of a code go to one partition, and the planned 21,000 RU/s are divided evenly over all partitions. A partition holds at most 50 GB, so **the share shrinks as links accumulate**:

  | At 100 GB/month | Partitions, at least | Share of each, at most |
  |---|---|---|
  | Start | 3 | 7,000 RU/s |
  | 6 months | 12 | 1,750 RU/s |
  | 12 months | 24 | 875 RU/s |

  In the load test's popularity model the top link gets 7.5% of clicks, about 1,450/s at peak. **At the design target, ordinary popularity is therefore enough to cause this within the first year**, without any link going viral. Above its share, Cosmos DB throttles the link and the other links in the same partition. More RU/s raise the share, but they are paid for on every partition, and none can exceed 10,000.
- **A database outage stops all redirects.** Cosmos DB is the only source of links.

## Reconsider when

- One partition's normalised RU use stays above 70% **while the others are clearly lower**, or redirects fail because of sustained throttling (429). Add the in-process cache first: it is the only option here that solves a popular link, because each replica then reads that link once per lifetime. If all partitions are high together, raise the autoscale maximum instead.
- Traffic is about to approach the design target. The risk above is then expected, not merely possible.
- New replicas starting with an empty cache overload the database. Only then add Redis. Use Azure Managed Redis: Azure Cache for Redis closed to new customers in April 2026 and retires in September 2028.

## Also rejected

**Caching redirects at Front Door.** It is the cheapest per hit, but cached hits never reach us, so clicks would be uncounted and takedowns slow.

Sources: [Cosmos DB partitioning](https://learn.microsoft.com/azure/cosmos-db/partitioning), [service limits](https://learn.microsoft.com/azure/cosmos-db/concepts-limits), [Azure Cache for Redis retirement](https://learn.microsoft.com/azure/azure-cache-for-redis/retirement-faq)
