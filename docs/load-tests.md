# Load tests

[`tests/load/redirect.js`](../tests/load/redirect.js) sends redirects at a fixed rate with [k6](https://grafana.com/docs/k6/). It is the baseline for any change to the redirect path, and it informed the decision not to cache ([ADR 0004](adr/0004-caching.md)).

**These numbers cannot show whether the 50 ms target is met in Azure.** The database is an emulator, and the load generator, services and database share one laptop.

## Run it

Start Snipr in Release. `LoadTest` raises the creation limit, so the test can create its links, and traces 1% of requests as in [ADR 0009](adr/0009-observability.md):

```powershell
Remove-Item -Recurse -ErrorAction Ignore src/Snipr.AppHost/bin/Debug
$env:Configuration = 'Release'; $env:LoadTest = 'true'
dotnet run --project src/Snipr.AppHost
```

`dotnet run -c Release` does not work here: the Aspire CLI ignores it and starts the Debug build. It also remembers which build a folder used, and starts an existing Debug build whatever `Configuration` says. That is why the first line deletes it.

Then, in another terminal:

```powershell
docker run --rm -v "${PWD}/tests/load:/load:ro" -e RATE=300 -e DURATION=30s grafana/k6:2.4.0 run /load/redirect.js
```

The first run also creates 10,000 links, which takes about half a minute. Run each rate five times, with nothing else busy on the machine.

## What it simulates

- **Requests arrive at a fixed rate**, whether or not earlier ones have finished, as they do from real users. A test that waits for each response slows down with the server and hides the problem.
- **Popularity is uneven.** A link's share of the clicks falls roughly as 1/rank, and the top link gets 7.5%. Even traffic would hide the effect of a popular link.
- **1% of codes do not exist**, to exercise 404s.

A run passes when p95 is under 50 ms, over 99.9% of answers are right and no request was skipped. Never read latency alone: refused connections count as 0 ms, so an overloaded run can still show a good p95.

## Results

Measured on an Intel i7-1370P laptop on 2026-12-27.

Five runs of 30 seconds per rate, with the rates interleaved:

| Rate | Runs that passed | Median | p95 | p99 |
|---|---|---|---|---|
| **300/s (baseline)** | 5 of 5 | 5.1–5.7 ms | 6.2–10.2 ms | 7.7–12.7 ms |
| 400/s | 5 of 5 | 5.0–5.4 ms | 6.3–7.4 ms | 7.3–9.9 ms |
| 500/s | 3 of 5 | 5.5–201 ms | 7.0–1,050 ms | 8.4–1,140 ms |
| 600/s | 5 of 5 | 6.0–6.3 ms | 8.8–17.4 ms | 12–64 ms |

One three-minute run at 300/s gave the same result: median 5.1 ms, p95 6.5 ms. A single short run at 1,000/s was overloaded, with refused connections.

- **400/s was the highest rate that was reliable at every step up to it.** From 500/s, some runs stall and never catch up, because requests keep arriving while a queue builds. 600/s happened to avoid it. The cause of the stalls is not known.
- **The limit is in the database call**, meaning the Cosmos DB client and the emulator together. k6, Docker networking and the web server are not the limit: a separate check against `/alive`, which does no database work, handled 4,000/s with a p95 of 2.3 ms.

### With click recording

The same runs, with each redirect recording a click and the Event Hubs emulator receiving it:

| Rate | Runs that passed | Median | p95 | p99 |
|---|---|---|---|---|
| **300/s (baseline)** | 5 of 5 | 5.4–5.7 ms | 6.7–7.6 ms | 7.8–8.8 ms |
| 400/s | 3 of 5 | 6.1–7.8 ms | 7.7–313 ms | 9.2–326 ms |
| 500/s | 5 of 5 | 6.6–7.2 ms | 9.0–13.9 ms | 13–85 ms |
| 600/s | 0 of 5 | 143–1,070 ms | 286–2,570 ms | 307–2,590 ms |

**At 300/s nothing changed, but 300/s is now the highest rate that is reliable at every step up to it.** The cause was only investigated at 600/s, where it is mostly the emulator and not the redirect. Five more runs at 600/s for each case:

| At 600/s | Runs that passed |
|---|---|
| Code without click recording, measured again | 3 of 5 |
| Click recording, emulator frozen | 4 of 5 |
| Click recording, emulator running | 0 of 5 |

- **Recording a click costs nothing measurable.** With the emulator frozen, redirects behave as they did before.
- **The emulator and its storage use about 0.9 of a CPU core** on the same laptop. In Azure, Event Hubs runs elsewhere.
- **Sending costs the service about 0.04 ms of CPU per click**, measured alone on an idle machine.
- The frozen runs also show that redirects keep working when Event Hubs hangs, which is harder to handle than a refused connection.

### With the worker counting clicks

`LoadTest` leaves the worker stopped, because it would overload the one Cosmos DB emulator and falsify the results. Two runs of 25 seconds each at 300/s on 2026-12-28, with a 20-second window so that every run includes saves:

| Worker | p95 |
|---|---|
| Stopped | 8.7–12 ms |
| Running, with its own Cosmos DB emulator | 15–27 ms |
| Running, sharing the emulator, one save at a time per partition | 239–1,620 ms |
| Running, sharing the emulator, eight at a time | 4,190–4,980 ms |

- **The shared database is the cause**, not the redirect service. This is why clicks need their own throughput in Azure.
- **Counting saves about one document for every two clicks.** 58,587 clicks became 27,369 documents, because each link is spread over 32 partitions. A longer window would combine more.
- **The totals were exact.** They matched the number of events in Event Hubs in both runs where this was checked, one of them after killing the worker halfway.

### If a cache is added later

- **Restart Snipr before each run.** Entries left from the previous run would make the cache look better than it is.
- **Run for several cache lifetimes.** A shorter run measures only a filling cache and never an expiry.
- **Compare the same rates**, and count a rate as reached only if all five runs pass.
- **One replica cannot show what a shared cache is for**, which is that new replicas start warm. That needs a run that restarts the redirect service while the cache stays up.
