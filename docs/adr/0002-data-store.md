# 0002: Cosmos DB, keyed by short code, one write region

**Status:** Accepted

## Problem

Store billions of small records that are read by one key, never joined and almost never updated, and keep serving reads when a region is lost.

## Options

| Option | For | Against |
|---|---|---|
| **Cosmos DB for NoSQL** | Partitions automatically, single-digit-millisecond point reads, atomic insert-if-absent, built-in expiry, 99.999% multi-region reads | Cost follows request design; proprietary API |
| Azure SQL or PostgreSQL | Familiar, flexible queries | One primary takes all writes; sharding and multi-region reads become our work. We would pay for joins we never use |
| Azure Table Storage | Much cheaper storage | Documented per-account request limits, no built-in expiry, weaker latency guarantees and failover |
| Redis as the main store | Fastest | Memory price for terabytes; replication is asynchronous, so acknowledged links could vanish |

An honest note: at a tenth of this scale PostgreSQL would be a perfectly good and simpler answer. Cosmos DB is justified by the volume together with multi-region reads, and by the learning goal.

## Decision

- **Partition key: the short code (`/id`).** Codes are numerous and evenly accessed, so load spreads, and every read names its partition. Its known weakness is a single viral code, which the in-process cache handles ([0004](0004-caching.md)).
- **Session consistency.** Strong and bounded staleness double the cost of each read. Links do not change, so stale data is mostly harmless. The one visible case is a new link briefly missing elsewhere, which writing it to Redis on creation makes rare.
- **One write region, several read regions.** Uniqueness is only atomic within a write region. Several write regions could confirm the same alias to two users and later discard one.
- **Autoscale up to the no-cache load** (21,000 RU/s at the design target).
- **Separate containers for links and clicks**, so analytics cannot throttle redirects.

## Consequences

- Creation is unavailable while the write region fails over. That is acceptable: the 99.99% target covers redirects.
- Storage sets a floor on throughput of 10 RU/s of autoscale maximum per GB. Links that never expire eventually set the bill. Consider a default expiry before that matters.

## Reconsider when

We need queries across links, such as "all my links" once accounts exist. That needs a second container keyed by owner, not a different partition key here.

Sources: [service limits](https://learn.microsoft.com/azure/cosmos-db/concepts-limits), [partitioning](https://learn.microsoft.com/azure/cosmos-db/partitioning), [request cost](https://learn.microsoft.com/azure/cosmos-db/optimize-cost-reads-writes), [write conflicts](https://learn.microsoft.com/azure/cosmos-db/conflict-resolution-policies)
