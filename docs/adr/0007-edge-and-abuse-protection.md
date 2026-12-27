# 0007: Front Door Premium and layered limits

**Status:** Accepted

## Problem

Give users one global entry point that fails over between regions, and protect an anonymous public API that is attractive for phishing.

## Options for the edge

| Option | For | Against |
|---|---|---|
| **Front Door Premium** | Global routing and failover, managed WAF rules, private connection to Container Apps | $330/month before traffic; about $13,000/month in request charges at the design target |
| Front Door Standard | Lower base fee; rate limits and custom rules | No managed WAF rules and no Private Link, so the origin stays publicly reachable |
| Traffic Manager with Application Gateway | Regional control | DNS failover is slower because clients cache answers; a gateway per region |
| Expose Container Apps directly | Free | No WAF and no regional failover |

Front Door (classic) retires on 31 March 2027 and accepts no new profiles.

## Decision

Front Door Premium for a production-like deployment, with the origin reachable only through Private Link. A WAF that can be bypassed by calling the origin directly protects very little.

It is not needed to learn from the first deployment, and its base fee would dominate that bill. The roadmap therefore treats it as its own approval.

**Rate limits in two layers:**

1. **Front Door**, per client IP. It stops floods before they cost compute. It is approximate, because each edge location counts separately.
2. **The Links service**, stricter, on creation only, using ASP.NET Core's built-in limiter. Counts are per replica, so the real limit is the setting times the number of replicas. That is acceptable for abuse control. Exact limits would need a shared counter and make creation depend on another service.

**Creation is limited more tightly than redirects.** Many users can share one address behind a company or mobile network, and blocking their redirects breaks the product.

**Phishing** cannot be solved by validation, because a malicious URL is a valid URL. v1 has strict validation and a `disabled` flag. A reputation check is required before any public launch.

Sources: [WAF tiers](https://learn.microsoft.com/azure/frontdoor/web-application-firewall), [rate limits](https://learn.microsoft.com/azure/web-application-firewall/afds/waf-front-door-rate-limit), [Private Link](https://learn.microsoft.com/azure/container-apps/how-to-integrate-with-azure-front-door), [classic retirement](https://learn.microsoft.com/azure/frontdoor/classic-overview)
