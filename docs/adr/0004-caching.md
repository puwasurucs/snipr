# 0004: In-process cache first, then Redis

**Status:** Accepted, with Redis subject to measurement in phase 2

## Problem

Serve 19,300 lookups/s at peak within the latency target, survive viral links, and keep working when the cache does not.

## Does Redis earn its place?

Less obviously than expected:

- **Latency does not require it.** A Cosmos DB point read already fits well inside 50 ms.
- **The savings are small.** Reads avoided at a 90% hit rate are worth about $180/month at the design target, because autoscale has a 10% floor. A zone-redundant Redis costs a similar amount.
- **Hot keys are better solved in process**, with no network call.

What Redis does add is a cache shared by all replicas. New replicas start warm, scaling out does not multiply misses, and the database is protected during a deployment. That is worth having at this scale, but it is a benefit to measure and not to assume. Phase 2 therefore builds the in-process layer first, load tests it, adds Redis and compares.

## Decision

Two layers through .NET's `HybridCache`: memory in each replica, then Azure Managed Redis, then Cosmos DB (cache-aside).

Azure Cache for Redis is not an option for a new system: it closed to new customers in April 2026 and retires in September 2028.

| Problem | Answer |
|---|---|
| **Stampede:** a popular entry expires and every request hits the database | `HybridCache` runs one lookup per key **per replica**. With 20 replicas the worst case is 20 reads, not thousands, so no distributed lock is needed |
| **Synchronised expiry:** many entries expire together | Random variation in lifetimes |
| **Hot key:** one code gets most of the traffic | The in-process layer. Each replica asks Redis at most once per lifetime |
| **Unknown codes** requested repeatedly | Cache "not found" for about 30 s. Creating a link overwrites that entry in Redis |
| **Random-code flood** fills memory | Reject malformed codes first, cap the in-process cache size |
| **Stale data** after a takedown | In-process lifetime of about 60 s is the upper bound once Redis is cleared, since one replica cannot clear another's memory |
| **Redis failure** | Timeout in tens of milliseconds and a circuit breaker, then straight to the database |

Starting lifetimes, to be tuned by load tests: 60 s in process, 1 h in Redis, 30 s for "not found".

## To verify in phase 2

- `HybridCache` takes its lifetime before the lookup runs, so a shorter one for "not found" needs a second write or another library (FusionCache).
- Its behaviour when Redis hangs, as opposed to refusing connections.

## Alternatives rejected

- **Caching redirects at Front Door.** Cheapest per hit, but cached hits never reach us, so clicks would be uncounted and takedowns slow.
- **Write-through as the only strategy.** It fills the cache with links nobody opens.
- **Geo-replicated Redis.** Each region can rebuild its own cache; replication adds cost for data that is disposable.

Sources: [HybridCache](https://learn.microsoft.com/aspnet/core/performance/caching/hybrid), [Azure Cache for Redis retirement](https://learn.microsoft.com/azure/azure-cache-for-redis/retirement-faq)
