# Roadmap

One phase at a time, each reviewed before the next begins. Each phase ends with an explanation of what was built, why, and what breaks first at 10x load.

| Phase | Builds | Done when | Azure |
|---|---|---|---|
| **0. Foundation** | Repository, design, skeleton, CI | CI is green and both services start locally | No |
| **1. Local MVP** | Create and redirect on the Cosmos DB emulator; URL validation, aliases, expiry, idempotency keys, creation limit | Integration tests cover duplicate aliases, retried creates and expired links | No |
| **2. Caching** | k6 baseline, in-process cache, then Redis | Measured comparison of no cache, one layer and two; redirects work with Redis stopped **and** with Redis hanging | No |
| **3. Analytics** | Click buffer, Event Hubs emulator, worker, stats endpoint | Replayed events do not change totals; redirects work with Event Hubs stopped | No |
| **4. Resilience and observability** | Timeouts, circuit breakers, sampling, dashboards, failure tests | Every local row in the failure table has been provoked and observed | No |
| **5. Infrastructure as code** | Bicep, container images, deployment workflow | Templates compile and lint in CI; **nothing is deployed** | No |
| **6. First deployment** | One zone-redundant region, smallest sizes, managed identities, no Front Door | Smoke tests pass; access keys are disabled; teardown is tested | **Approval** |
| **7. Edge and cloud load test** | Front Door Premium, WAF, Private Link, a time-boxed load test | p95 under 50 ms at an agreed share of the target; the origin cannot be reached directly | **Approval** |
| **8. Multi-region** | Second region, Cosmos DB read region, regional Redis and Event Hubs | Redirects survive a simulated region loss; the outage is measured | **Approval** |

## Rules for phases that use Azure

1. A **monthly cost estimate** and explicit approval come first, for each phase.
2. The target subscription is confirmed by name. A login that happens to be on the machine is never used by default.
3. A budget alert exists before any other resource.
4. Load tests get their own estimate, because per-request charges add up fast.
5. Everything can be deleted with one command.

## Why this order

- **Behaviour before infrastructure.** Phases 1 to 5 are free, and mistakes there take minutes to fix.
- **Measure before caching.** Without a baseline there is no way to tell whether Redis helps.
- **Failure tests before deployment.** The availability estimate assumes redirects survive without Redis and Event Hubs. That must be proven before relying on it.
- **Multi-region last.** It roughly doubles the bill and only helps once one region is solid. Until then the 99.99% target is **not** met.

## Needed before phase 1

A decision on [short code generation](adr/0003-short-code-generation.md).
