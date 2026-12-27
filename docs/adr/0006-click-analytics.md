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

- **A plain bounded `Channel`, not the SDK's buffered client.** `EventHubBufferedProducerClient` makes the caller wait when its buffer is full, which would let analytics delay a redirect.
- **The buffer holds 50,000 clicks**, about 8 seconds of the design peak for one of three replicas. Clicks are collected for one second before each send.
- **A failed send is not repeated** beyond the SDK's own two retries. If Event Hubs stored a batch but its answer was lost, a retry stores the batch twice.
- **A normal stop sends what is buffered**, for about 5 seconds, or up to 10 if a connection attempt is in progress.
- **A missing connection string stops the service at startup.** Event Hubs being down must never affect redirects, but a wrong deployment should fail visibly instead of silently losing every click.
- **Only GET counts.** HEAD comes from link checkers and previews.

So **analytics are approximate by design**: a crash loses what is in the buffer, and a lost answer can count clicks twice. A guaranteed count would need a durable write before each redirect, which would let analytics failures break redirects. If clicks are ever billed, this decision must be revisited.

**Consuming.** A worker groups clicks in memory for a time window, updates counters, then records its position (a checkpoint). If it crashes before the checkpoint, the events are delivered again. To avoid counting them twice, each counter document belongs to one stream partition and stores the last sequence number applied:

```json
{ "id": "launch|2026-12-27|p07", "code": "launch", "clicks": 1204, "lastSequence": 88213377 }
```

Sequence numbers only increase within a partition, so the worker ignores anything at or below `lastSequence`. The count and the number are written together with an ETag check, so a replay or two workers briefly holding the same partition cannot double count. This does not catch a batch that was *sent* twice, because each copy has its own sequence numbers. There is no separate store of processed event IDs.

**Partitioning.** Events are sent without a partition key, so a viral link does not overload one partition. A link's daily total is then the sum of up to 32 small documents. Use 32 partitions from the start: the Standard tier cannot change the number later.

## Consequences

- Statistics lag by the length of the window.
- **The window controls the cost.** Popular links combine well; rarely clicked ones cost a full update each. Start at one minute, measure, then lengthen it.
- Events carry only the code and the time. No IP address. Referrer host and device class are added when a statistic uses them: until then they would be personal data collected for nothing.

## Reconsider when

- Peaks approach 40 throughput units, the Standard limit. First pack many clicks into one event.
- Someone wants arbitrary queries over clicks. Send raw events to an analytical store instead of adding more counters.

Sources: [Event Hubs limits](https://learn.microsoft.com/azure/event-hubs/event-hubs-quotas), [scaling](https://learn.microsoft.com/azure/event-hubs/event-hubs-scalability)
