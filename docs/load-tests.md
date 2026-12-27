# Load tests

[`tests/load/redirect.js`](../tests/load/redirect.js) sends redirects at a fixed rate with [k6](https://grafana.com/docs/k6/). It exists to compare designs: no cache, one cache layer, two.

**These numbers cannot show whether the 50 ms target is met in Azure.** The database is an emulator, and the load generator, services and database share one laptop.

## Run it

Start Snipr in Release, with the creation limit raised so the test can create its links, and 1% of traces as in [ADR 0009](adr/0009-observability.md):

```powershell
$env:Configuration = 'Release'; $env:CreatesPerMinute = '1000000'; $env:OTEL_TRACES_SAMPLER = 'traceidratio'; $env:OTEL_TRACES_SAMPLER_ARG = '0.01'
dotnet run --project src/Snipr.AppHost
```

`dotnet run -c Release` does not work here: the Aspire CLI ignores it and starts the Debug build.

Then, in another terminal:

```powershell
docker run --rm -v "${PWD}/tests/load:/load:ro" -e RATE=300 grafana/k6:2.4.0 run /load/redirect.js
```

The first run also creates 10,000 links, which takes about half a minute. Run it at least three times, with nothing else busy on the machine.

## What it simulates

- **Requests arrive at a fixed rate**, whether or not earlier ones have finished, as they do from real users. A test that waits for each response slows down with the server and hides the problem.
- **Popularity is uneven.** The link at rank *n* gets 1/*n* as many clicks as the first, so the top link gets about 7% of the traffic. Even traffic would make a cache look worse than it is.
- **1% of codes do not exist**, to exercise 404s.

Read latency together with the other thresholds. Refused connections count as 0 ms, so an overloaded run can still show a good p95.

## Results

Measured on an Intel i7-1370P laptop on 2026-12-27. Runs last 30 seconds, except one at 500/s and those above it, which searched for the limit in 10 seconds. A run passes when p95 is under 50 ms, over 99.9% of answers are right and no request was skipped.

### No cache

| Rate | Runs that passed | Median | p95 | p99 |
|---|---|---|---|---|
| **300/s (baseline)** | 5 of 5 | 5.2–5.5 ms | 6.4–7.1 ms | 7.3–8.8 ms |
| 400/s | 4 of 6 | 5.8–9.3 ms | 7–464 ms | 9–670 ms |
| 500/s | 2 of 3 | 6.4–751 ms | 9–1,690 ms | 16–1,770 ms |
| 600/s | 0 of 1 | 371 ms | 497 ms | 528 ms |
| 1,000/s | 0 of 1 | 1.5 s | 1.9 s | 3.3 s |

**The database is the limit.** `/alive`, which takes the same path without a database call, handled 4,000/s with a p95 of 2.3 ms. During overload the emulator used about three CPU cores. The median of `/alive` was 1.2 ms, so roughly 4 ms of each redirect is the database read.

**Overload is sudden.** Between 300/s and 600/s the p95 grows about 70 times. Once requests arrive faster than the database answers, they queue, and each one waits for all those before it.

### What to compare next

With an in-process cache, most reads should never reach the database. Expect a lower median at 300/s and, more importantly, a much higher rate before overload.
