# 0006: Event Hubs and idempotent counters

**Status:** Accepted

## Problem

Count 3,860 clicks/s (19,300/s at peak) without slowing or endangering redirects.

## Options for transport

| Option | For | Against |
|---|---|---|
| Update the counter during the redirect | Simple | Puts a database write on the critical path; one viral link becomes one contended document |
| **Event Hubs** | Built for high-volume streams, ordered partitions, replay | At-least-once delivery, so consumers must handle duplicates |
| Service Bus | Per-message handling, dead-lettering | Those features cost throughput and money, and no single click needs them |
| Storage Queue | Cheapest | No ordered replay, small batches |

Event Hubs fits because clicks are a stream of facts and not individual tasks.

## Decision

**Producing.** The redirect puts the click in a bounded in-memory buffer and responds. A background task sends batches. When the buffer is full, clicks are dropped and counted in a metric.

So **analytics are approximate by design**: a crash loses what is in the buffer. A guaranteed count would need a durable write before each redirect, which would let analytics failures break redirects. If clicks are ever billed, this decision must be revisited.

**Consuming.** A worker groups clicks in memory for a time window, updates counters, then records its position (a checkpoint). If it crashes before the checkpoint, the events are delivered again. To avoid counting them twice, each counter document belongs to one stream partition and stores the last sequence number applied:

```json
{ "id": "launch|2026-12-27|p07", "code": "launch", "clicks": 1204, "lastSequence": 88213377 }
```

Sequence numbers only increase within a partition, so the worker ignores anything at or below `lastSequence`. The count and the number are written together with an ETag check, so a replay or two workers briefly holding the same partition cannot double count. There is no separate store of processed event IDs.

**Partitioning.** Events are sent without a partition key, so a viral link does not overload one partition. A link's daily total is then the sum of up to 32 small documents. Use 32 partitions from the start: the Standard tier cannot change the number later.

## Consequences

- Statistics lag by the length of the window.
- **The window controls the cost.** Popular links combine well; rarely clicked ones cost a full update each. Start at one minute, measure, then lengthen it.
- Events carry the code, time, referrer host and device class. No IP address.

## Reconsider when

- Peaks approach 40 throughput units, the Standard limit. First pack many clicks into one event.
- Someone wants arbitrary queries over clicks. Send raw events to an analytical store instead of adding more counters.

Sources: [Event Hubs limits](https://learn.microsoft.com/azure/event-hubs/event-hubs-quotas), [scaling](https://learn.microsoft.com/azure/event-hubs/event-hubs-scalability)
