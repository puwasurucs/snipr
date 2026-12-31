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
{ "id": "launch|2026-12-27|p07", "code": "launch", "day": "2026-12-27", "clicks": 1204, "lastSequence": 88213377 }
```

Sequence numbers only increase within a partition, so the worker ignores anything at or below `lastSequence`. The count and the number are written together with an ETag check, so a replay or two workers briefly holding the same partition cannot double count. This does not catch a batch that was *sent* twice, because each copy has its own sequence numbers. There is no separate store of processed event IDs.

- **The worker remembers every sequence number in the window, not just a count.** After a crash, a repeated window can overlap a saved total, and only the clicks after `lastSequence` may be added.
- **Positions are kept in Blob Storage**, the store the SDK's processor supports. It also divides the partitions between workers. Keeping them in Cosmos DB would avoid one more resource, but we would have to write and maintain that part ourselves.
- **Totals are saved one at a time per partition.** With 32 partitions, eight at a time would mean bursts of up to 256 writes. In the [load test](../load-tests.md) that slowed redirects far more.
- **If the database is down, the worker stops reading** and tries again every few seconds, so the backlog waits in Event Hubs and not in memory. While catching up, it also saves after 50,000 clicks per partition, because a backlog arrives much faster than new clicks.
- **An unreadable event is logged and skipped.** Trying again cannot succeed and would block its partition for good.
- **Sequence numbers start again if the hub is recreated.** Existing totals of that day would then ignore new clicks, and the saved positions would point into the old hub. When replacing the hub, delete the positions and start a new `clicks` container.

**Partitioning.** Events are sent without a partition key, so a viral link does not overload one partition. A link's daily total is then the sum of up to 32 small documents. Use 32 partitions from the start: the Standard tier cannot change the number later.

## Consequences

- Statistics lag by the length of the window.
- **The window controls the cost.** Popular links combine well; rarely clicked ones cost a full update each. Start at one minute, measure, then lengthen it.
- **Clicks need their own throughput in Azure.** Sharing one emulator with the worker made redirects miss their target, and separate emulators fixed it.
- **Saving one at a time may be too slow in Azure.** At about 10 ms per total, 32 partitions save roughly 3,200 a second, against 3,860 clicks a second on average and few repeats among rarely clicked links. Measure it in phase 7, and save several at a time if the worker falls behind.
- **Statistics cover at most 30 days.** A link adds up to 32 documents a day and can live for 10 years, so an all-time total would make each request read more and more. If one is needed, keep it in a document of its own.
- **Days before the link was created are left out**, because an expired alias can be claimed again. Its previous link stopped redirecting at least 30 days earlier, so the two never share a day. If the Redirect clock runs slightly behind, the first clicks on a link created just after midnight UTC can fall on the day before and stay hidden.
- **Check the index in the first Azure deployment.** The emulator does not prove that the statistics query uses it, or what a request costs.
- Nothing deletes old totals yet.
- Events carry only the code and the time. No IP address. Referrer host and device class are added when a statistic uses them: until then they would be personal data collected for nothing.

## Reconsider when

- Peaks approach 40 throughput units, the Standard limit. First pack many clicks into one event.
- Someone wants arbitrary queries over clicks. Send raw events to an analytical store instead of adding more counters.

Sources: [Event Hubs limits](https://learn.microsoft.com/azure/event-hubs/event-hubs-quotas), [scaling](https://learn.microsoft.com/azure/event-hubs/event-hubs-scalability)
