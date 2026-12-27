# 0005: 302, not 301

**Status:** Accepted

## Problem

Which redirect status should a short link return? It decides whether the browser comes back to us.

| Option | Behaviour | Consequence |
|---|---|---|
| 301 Moved Permanently | Browsers may cache it indefinitely | Fewer requests, but repeat clicks are invisible, and expiry and takedown do not reach people who already clicked |
| **302 Found** | Not cached unless told to | Every click reaches us: accurate counts, expiry and takedown work |
| 307 Temporary Redirect | Like 302 but keeps the HTTP method | The difference only matters for non-GET requests, which we do not accept |
| 301 with a short `Cache-Control` | Cached for a limited time | A middle ground: less load, slightly wrong counts |

## Decision

302 with `Cache-Control: no-store`.

Analytics and expiry are v1 features and takedown is a safety requirement. A 301 breaks all three, and **cannot be undone**: once a browser has cached it, we have no way to correct it.

The cost is real. We serve every repeat click, and Front Door charges per request. If that becomes the largest problem, a 301 with a short lifetime is the first thing to try.

Search engines tend to credit the short URL rather than the destination on a 302. That does not matter for this product.
