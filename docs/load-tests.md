# Load tests

[`tests/load/redirect.js`](../tests/load/redirect.js) sends redirects at a fixed rate with [k6](https://grafana.com/docs/k6/). It exists to compare designs: no cache, one cache layer, two.

**These numbers cannot show whether the 50 ms target is met in Azure.** The database is an emulator, and the load generator, services and database share one laptop.

## Run it

Start Snipr in Release. `LoadTest` raises the creation limit, so the test can create its links, and traces 1% of requests as in [ADR 0009](adr/0009-observability.md):

```powershell
$env:Configuration = 'Release'; $env:LoadTest = 'true'
dotnet run --project src/Snipr.AppHost
```

`dotnet run -c Release` does not work here: the Aspire CLI ignores it and starts the Debug build.

Then, in another terminal:

```powershell
docker run --rm -v "${PWD}/tests/load:/load:ro" -e RATE=300 -e DURATION=30s grafana/k6:2.4.0 run /load/redirect.js
```

The first run also creates 10,000 links, which takes about half a minute. Run each rate five times, with nothing else busy on the machine.

## What it simulates

- **Requests arrive at a fixed rate**, whether or not earlier ones have finished, as they do from real users. A test that waits for each response slows down with the server and hides the problem.
- **Popularity is uneven.** A link's share of the clicks falls roughly as 1/rank, and the top link gets 7.5%. Even traffic would make a cache look worse than it is.
- **1% of codes do not exist**, to exercise 404s.

A run passes when p95 is under 50 ms, over 99.9% of answers are right and no request was skipped. Never read latency alone: refused connections count as 0 ms, so an overloaded run can still show a good p95.

## Results

Measured on an Intel i7-1370P laptop on 2026-12-27.

### No cache

Five runs of 30 seconds per rate, with the rates interleaved:

| Rate | Runs that passed | Median | p95 | p99 |
|---|---|---|---|---|
| **300/s (baseline)** | 5 of 5 | 5.1–5.7 ms | 6.2–10.2 ms | 7.7–12.7 ms |
| 400/s | 5 of 5 | 5.0–5.4 ms | 6.3–7.4 ms | 7.3–9.9 ms |
| 500/s | 3 of 5 | 5.5–201 ms | 7.0–1,050 ms | 8.4–1,140 ms |
| 600/s | 5 of 5 | 6.0–6.3 ms | 8.8–17.4 ms | 12–64 ms |

One three-minute run at 300/s gave the same result: median 5.1 ms, p95 6.5 ms. A single short run at 1,000/s was overloaded, with refused connections.

- **400/s is the highest rate that is reliable at every step up to it.** From 500/s, some runs stall and never catch up, because requests keep arriving while a queue builds. 600/s happened to avoid it. The cause of the stalls is not known.
- **The limit is in the database call**, meaning the Cosmos DB client and the emulator together. k6, Docker networking and the web server are not the limit: a separate check against `/alive`, which does no database work, handled 4,000/s with a p95 of 2.3 ms.

### Comparing the cache layers

- **Restart Snipr before each run.** Redis would otherwise keep entries from the previous run and look better than it is.
- **Use `DURATION=3m`.** Entries live 60 seconds in process, so a 30-second run measures only a filling cache and never an expiry.
- **Compare the same rates**, and count a rate as reached only if all five runs pass.
- **One replica cannot show what Redis is for.** [ADR 0004](adr/0004-caching.md) wants it so that new replicas start warm and the database is protected during a deployment. That needs a run that restarts the redirect service while Redis stays up.
