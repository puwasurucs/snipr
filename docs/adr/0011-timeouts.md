# 0011: One time limit per request, no circuit breaker

**Status:** Accepted

## Problem

A database that is slow or frozen is worse than one that is down, because requests wait and pile up. The Cosmos DB client is built to keep trying: through the gateway one attempt may take 65 seconds and is repeated, and when throttled it retries for up to 30 seconds. A browser has long given up by then.

Measured with a proxy between the service and the emulator, on 2026-12-31:

| Database | Before | With this decision |
|---|---|---|
| Stops answering | No answer after 75 s | 503 after 1 s |
| Refuses connections | 500 after 7 s | 503 after 1 s |

## Decision

**One limit for the whole request, not one per call:** 1 second for a redirect, 5 seconds for creating a link or reading its statistics. ASP.NET Core's request timeouts end the request, which cancels the database call. The limit includes the client's own retries, so there is still only one layer that retries.

- **1 second** is 20 times the p95 target, so it does not cut off normal slowness, and a waiting visitor has not yet left.
- **5 seconds**, because a create makes several calls. It is below the 10 seconds after which the web app stops waiting, so a user sees our answer and not a lost connection.
- **The wait is ended in our code too** (`WaitAsync`). While the database client connects for the first time it does not look at the cancellation.

- **The redirect service makes one lookup before it accepts traffic.** The first lookup in a new process also connects to the database. It took 1.8 seconds, longer than the limit, and 0.1 seconds with the lookup at startup. If the database does not answer within 10 seconds the service starts anyway, so that it is there when the database comes back.

**503 when the database is overloaded or unreachable, 500 for anything else.** A 500 should mean a bug in the service.

**A create that timed out may still have succeeded.** Its outcome is unknown, so retrying it with the same `Idempotency-Key` gives one link. The web app does this.

**No circuit breaker.** It would stop calling the database after a number of failures, to fail faster and to let the database recover. Neither is worth its risk here:

- **It would turn a partial failure into a full one.** One popular link can be throttled while every other link works ([ADR 0004](0004-caching.md)). A breaker counts those failures and then blocks all links.
- **There is nothing to fall back on.** Without the database a redirect cannot be answered, so the visitor gets the same error, only sooner.
- **The limit already prevents the pile-up.** With the database frozen and 500 requests a second, one instance in a test had at most 500 requests waiting, used about 66 MB more memory, and answered normally on the first request after recovery.

The analytics worker has no limit of its own. Nobody waits for it, and its backlog stays in Event Hubs.

## Consequences

- A redirect that needs more than 1 second fails, even if it would have succeeded.
- While the database is down, a new replica takes up to 10 seconds longer to start.
- The Links service has no lookup at startup, because its limit leaves room for the first connection.
- **Check the limit in the first Azure deployment.** The emulator only supports the gateway. In direct mode, the default in Azure, the client uses other timeouts, and the first connection crosses a real network.

## Reconsider when

- Redirects can be answered without the database, from a cache or a second region. A breaker per region then has somewhere to send the traffic.
- Waiting requests use too much memory at a higher rate. Limit how many may wait before adding a breaker.

Sources: [request timeouts](https://learn.microsoft.com/aspnet/core/performance/timeouts), [resilient Cosmos DB applications](https://learn.microsoft.com/azure/cosmos-db/conceptual-resilient-sdk-applications), [circuit breaker](https://learn.microsoft.com/azure/architecture/patterns/circuit-breaker), [the client's gateway timeouts](https://github.com/Azure/azure-cosmos-dotnet-v3/blob/master/Microsoft.Azure.Cosmos/src/HttpClient/HttpTimeoutPolicyDefault.cs)
