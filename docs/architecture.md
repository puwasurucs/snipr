# Architecture

This describes the target design. Creating links and redirecting work locally today; [roadmap.md](roadmap.md) says what is built when. The reasons behind each choice, and what was rejected, are in the [decision records](adr/).

## 1. Requirements

**Functional (v1):** shorten a URL with an optional alias and expiry, redirect a code to its URL, and show click analytics that are processed asynchronously. User accounts, billing and custom domains are out of scope.

**Quality targets:**

| Target | Value | What it forces |
|---|---|---|
| Writes | 100M/month | Code generation without a central bottleneck |
| Reads | 100 per write | Optimise the redirect path; everything else is secondary |
| Peak | 5x average | Autoscaling, and headroom that already exists when the peak arrives |
| Redirect p95 | < 50 ms at the server | No synchronous work beyond one lookup |
| Redirect availability | 99.99% (4.3 min/month) | More than one region (section 7) |
| Isolation | Redirects survive loss of cache or analytics | Both are optional dependencies on the redirect path |

The key observation is the asymmetry. Redirects are 99% of the traffic, are read-only, and are the only part with a strict target. So the design keeps that path as short as possible and lets the other parts be slower, later or briefly unavailable.

## 2. Capacity estimates

Assumptions: a 30-day month, about 1 KB stored per link including index, 1 RU per 1 KB point read, about 6 RU per create. An `Idempotency-Key` roughly doubles the cost of a create, in a separate container.

| Quantity | Average | Peak (5x) |
|---|---|---|
| Creates | 39/s | 193/s |
| Redirects | 3,860/s | 19,300/s |
| Cosmos DB for links, 90% cache hits | 620 RU/s | 3,100 RU/s |
| Cosmos DB for links, **no cache** | 4,100 RU/s | **20,450 RU/s** |
| Click events | 3,860/s | 19,300/s |
| Link storage | 100 GB/month, 1.2 TB/year | |

Four things follow from these numbers:

1. **Provision Cosmos DB for the no-cache row.** If it is sized for 90% hits, losing Redis becomes a redirect outage. Autoscale makes this affordable: a maximum of 21,000 RU/s idles at 10% of that and is billed by the highest rate reached each hour.
2. **Storage eventually drives throughput.** The autoscale maximum cannot be set below 10 RU/s per stored GB. At about 2.1 TB (21 months) that floor passes the 21,000 RU/s the traffic needs. Links without an expiry are the reason.
3. **One very popular link can exceed one partition.** Every request for a code goes to a single partition, which is capped at 10,000 RU/s and gets only its share of the container's total. In-process caching solves this; adding RU/s does not.
4. **Analytics may cost more database throughput than redirects.** Each counter update is a read plus a replace (about 11 RU). If a one-minute window holds 100,000 distinct links, that is about 18,000 RU/s. The flush window is therefore the main cost control in [ADR 0006](adr/0006-click-analytics.md).

### What the full design target would cost

These are the usage-driven items at 10 billion redirects/month, from the public Azure price list (Sweden Central, Front Door Zone 1, USD, read 2026-12-27). It is an order-of-magnitude check for design decisions, not a quote or a deployment estimate.

| Item | Per month | Note |
|---|---|---|
| Log ingestion, 1 KB per request, unsampled | ~$29,900 | Hence [sampling](adr/0009-observability.md) |
| Front Door Premium requests | ~$13,000 | Plus a $330 base fee and egress |
| Container Apps request charge | ~$4,000 | Consumption plan rate; compare a dedicated profile before running at this scale |
| Event Hubs events and throughput | ~$370–720 | 4 to 20 throughput units |
| Cosmos DB throughput for links, 0% to 90% cache hits | ~$360 to ~$180 | The 90% figure is the 10% autoscale floor |
| Cosmos DB storage, after one year | ~$300 | Grows every month |

At this scale, **per-request charges and logs dominate, not the database**. A learning deployment has almost no traffic, so its bill is mainly the fixed base fees; the roadmap estimates that separately before anything is created.

## 3. System overview

```mermaid
flowchart LR
    user([Client]) --> fd[Front Door Premium<br/>TLS, WAF, rate limits, failover]

    subgraph region[Region, zone redundant]
        redirect[Redirect service<br/>GET /code]
        links[Links service<br/>create, stats]
        worker[Analytics worker]
        redis[(Managed Redis)]
        hub[[Event Hubs]]
        cosmosLinks[(Cosmos DB<br/>links)]
        cosmosClicks[(Cosmos DB<br/>clicks)]
    end

    fd -->|"/*"| redirect
    fd -->|"/api/*"| links
    redirect -->|1. lookup| redis
    redirect -->|2. on miss| cosmosLinks
    redirect -.->|3. best effort| hub
    links --> cosmosLinks
    links -->|warm new link| redis
    links -->|read stats| cosmosClicks
    hub --> worker --> cosmosClicks
```

There are three workloads because they differ in how they scale and how they may fail, not because there are three nouns in the domain:

| Workload | Scales on | If it is down |
|---|---|---|
| Redirect | HTTP concurrency | The product is down |
| Links | HTTP concurrency, about 1% of redirect traffic | No new links; existing ones work |
| Analytics worker | Event Hubs backlog | Statistics lag and then catch up |

They live in one repository and share one database account. The services do not call each other, so no failure can travel between them over HTTP.

## 4. API

| Method and path | Purpose | Responses |
|---|---|---|
| `POST /api/links` | Create a link | 201, 400 invalid, 409 alias taken, 422 key reused for another request, 429 |
| `GET /api/links/{code}/stats` | Aggregate clicks | 200, 404 |
| `GET` or `HEAD /{code}` | Redirect | 302, 404 unknown, 410 expired or disabled |
| `GET /health`, `GET /alive` | Readiness, liveness | 200, 503. For the platform; not routed from Front Door |

```http
POST /api/links
Idempotency-Key: 6f1c0c1e-7c0e-4c55-9f0a-0d7f8c1f7a52

{ "url": "https://example.com/a/long/path", "alias": "launch", "expiresAt": "2027-03-01T00:00:00Z" }
```

```http
201 Created
Location: https://<host>/launch

{ "code": "launch", "shortUrl": "https://<host>/launch", "url": "https://example.com/a/long/path", "expiresAt": "2027-03-01T00:00:00Z" }
```

**Validation:** absolute `http` or `https` URLs only, at most 2,048 characters, no embedded credentials, and not pointing back at Snipr (redirect loops). The URL is stored in ASCII form, because it is returned in a header. Expiry is at most 10 years ahead. Aliases are 4–32 characters of `[A-Za-z0-9_-]`, excluding reserved words such as `health`. Codes are case-sensitive.

**No accounts means no ownership.** In v1 nobody can edit or delete a link through the API, and anyone who knows a code can read its totals. Statistics therefore hold only aggregates: no IP addresses and no full referrer URLs.

## 5. Data model

**Container `links`**, partition key `/id`, where the ID is the short code:

```json
{
  "id": "launch",
  "url": "https://example.com/a/long/path",
  "creationId": "9f86d081884c7d65...",
  "createdAt": "2026-12-27T10:00:00Z",
  "expiresAt": "2027-03-01T00:00:00Z",
  "disabled": false,
  "ttl": 8121600
}
```

- Each redirect is a point read by ID and partition key, the cheapest and fastest operation Cosmos DB has.
- Creation is an insert that fails if the ID exists. That gives atomic uniqueness for both generated codes and aliases with no lock and no prior read.
- `creationId` identifies the create call. When an insert conflicts, it tells "my own earlier attempt succeeded" apart from "someone else has this code". Without it, a retry after a lost response would wrongly report the alias as taken.
- `ttl` is set to the expiry plus 30 days. During those 30 days the service answers 410. Without this grace period, someone could claim an expired alias at once and hijack links that are already printed or shared.
- Only the ID is indexed. No query uses the other fields, and indexing them makes every write dearer.

**Container `idempotency`**, partition key `/id`, 24-hour TTL. It stores a hash of the key, a hash of the request and the chosen code. It is written *before* the link, so a retry after a crash finds the chosen code and finishes the same create instead of making a second link.

**Container `clicks`**, partition key `/code`, one document per link, day and event stream partition. Its layout is what makes event handling idempotent; see [ADR 0006](adr/0006-click-analytics.md). It has its own throughput so an analytics burst cannot throttle redirects.

## 6. Key flows

### Redirect

```mermaid
sequenceDiagram
    participant C as Client
    participant R as Redirect service
    participant M as In-process cache
    participant K as Redis
    participant D as Cosmos DB
    participant Q as Memory buffer
    participant E as Event Hubs

    C->>R: GET /launch
    R->>R: Reject malformed codes (404, no lookup)
    R->>M: Get
    alt Not in process
        R->>K: Get, short timeout
        alt Not in Redis, or Redis unavailable
            R->>D: Point read
            R-->>K: Store, including "not found" briefly
        end
    end
    R->>R: Check expiry and disabled flag
    R-)Q: Enqueue click, drop if full
    R-->>C: 302 Location, Cache-Control no-store
    Q-)E: Publish in batches, off the request path
```

Expiry is checked on every request, not left to the cache lifetime. Otherwise a link could outlive its expiry by as long as it stays cached.

### Create

```mermaid
sequenceDiagram
    participant C as Client
    participant L as Links service
    participant D as Cosmos DB
    participant K as Redis

    C->>L: POST /api/links
    L->>L: Validate and rate limit
    opt Idempotency-Key present
        L->>D: Insert key and chosen code
        Note over L,D: Already exists means reuse the stored code
    end
    L->>D: Insert link if absent
    alt Conflict on a generated code
        L->>D: Retry with a new code
    else Conflict on an alias
        L-->>C: 409
    end
    L-->>K: Store link, replaces any cached "not found"
    L-->>C: 201
```

## 7. Availability

Published SLAs: Front Door 99.99%, Container Apps 99.95%, Cosmos DB 99.99% in one region and 99.999% for multi-region reads. The first two were read from a regional copy of the SLA pages; confirm them against the current global SLA document before the first deployment.

| Topology | Serial estimate | Downtime/month |
|---|---|---|
| Target | 99.99% | 4.3 min |
| One zone-redundant region | 99.99 × 99.95 × 99.99 = **99.93%** | ~30 min |
| Two active regions | about **99.99%** | ~4.3 min |

- **One region cannot meet the target**, whatever the code does. Zone redundancy survives a datacentre failure but does not raise the Container Apps SLA.
- **Two regions only just reach it.** Front Door alone uses the entire error budget. So 99.99% is an objective we measure ourselves against, not something Azure guarantees contractually.
- Redis and Event Hubs are missing from the calculation on purpose. That is only valid if redirects really work without them, so the roadmap tests it by stopping them.

The multi-region design runs redirects active-active, each region with its own Redis and Event Hubs, and Cosmos DB with **one write region**. With several write regions, two people could claim the same alias at the same moment and both be told they succeeded; Cosmos DB would later discard one. Losing the write region stops creation until failover but does not affect redirects.

## 8. Failure modes

| Failure | Effect on redirects | How it is handled |
|---|---|---|
| Redis down | Slower; Cosmos DB load rises up to 6.6x | Short timeout, circuit breaker, database sized for it |
| **Redis slow, not down** | The more dangerous case: each request waits for the client's timeout, 5 s by default | Timeout in tens of milliseconds, then the breaker opens |
| Event Hubs down | None | Bounded buffer, then clicks are dropped and counted in a metric |
| Worker down | None | Backlog waits in Event Hubs; default retention limits how long |
| Replica crash | In-flight requests fail; clients retry | At least 3 replicas across zones; buffered clicks are lost |
| Popular link expires from cache | Many simultaneous misses | One lookup per key per replica |
| Viral link | One partition would overload | In-process cache: at most one lookup per replica per cache lifetime |
| Scan of random codes | Misses reach the database | Format check, brief "not found" caching, rate limits, bounded cache |
| Cosmos DB throttles (429) | Some misses fail | SDK retries with backoff; alert on sustained 429 |
| Zone lost | Brief errors | Zone redundancy, minimum of 3 replicas |
| Region lost | Down until phase 8, then failover | Front Door health probes and a second region |
| Bad deployment | Possibly everything | Gradual revision traffic shift and rollback |

Liveness checks never test a dependency. If they did, a database outage would make the platform restart every healthy replica and turn a partial failure into a full one.

Retries use exponential backoff with jitter, are capped, and happen at **one** layer only. Three layers that each try three times turn one failed call into 27.

## 9. Security

- **Edge:** Front Door Premium with managed WAF rules and rate limits. The origin is reachable only through Private Link, so the WAF cannot be bypassed.
- **Identity:** managed identities everywhere, with key-based access disabled where the service allows it. CI signs in with OIDC, so there is no stored cloud secret. Key Vault is only for secrets that cannot be replaced by an identity; today there are none.
- **Abuse:** the main risk of a public shortener is phishing. Controls are strict URL validation, creation limits and a `disabled` flag for takedown. A disabled link stops working within one in-process cache lifetime. Reputation checks come before any public launch.
- **No server-side fetching:** Snipr never requests the submitted URL, which removes server-side request forgery as a class. Link previews would reintroduce it.
- **Client IP:** used for rate limits only and trusted only when the request came through Front Door. It is never stored.

## 10. Well-Architected summary

| Pillar | Main decision | Accepted trade-off |
|---|---|---|
| Reliability | Optional dependencies on the redirect path; two regions | Clicks may be lost; higher cost |
| Security | Private origin, no stored credentials | Front Door Premium instead of Standard |
| Cost | Autoscale, sampling, batching | Less detailed telemetry and delayed statistics |
| Operations | One repository, Bicep, one local start command | Shared release pipeline |
| Performance | Point reads and two cache layers | Changes take up to a cache lifetime to appear |

## 11. What breaks first at 10x

At 10x (193,000 redirects/s at peak):

1. **Event Hubs Standard.** One event per click needs 193 throughput units; the limit is 40. Packing many clicks into one event fixes this before a dearer tier is needed.
2. **Cost of per-request services.** Front Door requests alone would be roughly $126,000/month.
3. **Counter writes in Cosmos DB.** Long before this point, raw events should go to a store built for analytics.

The redirect path itself is not on the list. It is stateless, its reads are spread evenly by code, and popular links are absorbed in process.
