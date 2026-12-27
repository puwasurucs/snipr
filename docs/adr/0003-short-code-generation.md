# 0003: How short codes are generated

**Status:** Accepted on 2026-12-27

## Problem

Produce about 40 codes/s (193/s at peak) that are unique, short and quick to create, without a bottleneck. In five years that is 6 billion codes.

Base62 (`0-9A-Za-z`) gives 3.5 trillion codes at 7 characters and 218 trillion at 8.

## Options

### A. Counter and base62

Increment a number and encode it. Replicas reserve ranges of, say, 10,000 numbers so they rarely coordinate.

- **For:** collisions are impossible; the shortest codes; one insert per link.
- **Against:** codes are sequential. Anyone can walk through every link ever made and see how many are created per day. Scrambling the number hides the order, but it is obfuscation that depends on a secret. The range allocator is also a new shared dependency for creation, and is harder to run across regions.

### B. Random

Take 8 characters from a cryptographic random generator and insert. If the code exists, try again.

- **For:** no shared state or coordination, the same in every region, codes cannot be predicted. The database's uniqueness check is needed for aliases anyway, so this adds no component.
- **Against:** occasional retries, and codes slightly longer than a counter's.

### C. Hash of the URL

Hash the URL and keep the first characters.

- **For:** the same URL always gives the same code, which removes duplicates.
- **Against:** that is wrong for these features: two people shortening one URL need separate expiry and statistics. Truncated hashes collide as often as random codes, but a retry gives the same answer unless salt is added, and with salt it is option B with more steps. Someone can also test whether a given URL has been shortened.

### D. Pre-generated keys

A background job fills a pool of unused codes and creation takes one.

- **For:** no collisions at creation time; predictable latency.
- **Against:** a new service, store and job, plus atomic hand-out, refill alerts and lost keys after crashes. If the pool runs dry, creation stops. It avoids a retry that option B almost never needs.

## Comparison

| | A. Counter | B. Random | C. Hash | D. Pre-generated |
|---|---|---|---|---|
| Extra infrastructure | Range allocator | **None** | **None** | Service, store, job |
| Collisions | **None** | Rare, retried | Rare, awkward | **None** |
| Predictable codes | Yes | **No** | Testable by URL | **No** |
| Works in several regions | Needs separate ranges | **Unchanged** | **Unchanged** | Needs separate pools |

### Seven or eight characters?

With random codes, length is mainly about **scanning**, not collisions. This is the chance that a random guess finds a real link:

| Length | After 1 year | After 5 years | Creates needing a retry (year 5) |
|---|---|---|---|
| 7 | 1 in 2,900 | 1 in 590 | 0.17% |
| 8 | 1 in 182,000 | 1 in 36,000 | 0.003% |

Collisions are negligible at both lengths. Scanning is not: at 7 characters, one client making 1,000 guesses a minute finds about two links every minute by year five.

## Recommendation

**Option B with 8 characters.** It reuses a guarantee the database already provides, needs no new component and makes scanning unrewarding. The price is one more character than strictly necessary.

Choose A if the shortest possible code matters more than privacy. Choose D mainly to practise building a key service.

Whatever is chosen, short links are not secrets. They leak through browser history, chat previews and logs.

## Decision

**Option B: 8 random base62 characters**, inserted only if absent.

- A taken code is replaced by a new one, at most 5 times. At the year-5 collision rate, five failures in a row are practically impossible, so reaching the limit means something else is wrong and the request fails.
- Aliases share the same container, so a generated code can never collide with an alias unnoticed.

Reconsider the length when the share of requests for unknown codes shows that scanning finds real links.
