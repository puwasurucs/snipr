# 0001: Three workloads on Azure Container Apps

**Status:** Accepted

## Problem

Redirects, link creation and analytics have very different load (100:1:100) and very different consequences when they fail. How should they be split, and where should they run?

## Options for the split

| Option | For | Against |
|---|---|---|
| One application | Simplest to build and deploy | An analytics memory leak or a bad create release takes redirects down; everything scales together |
| **Three workloads, one repository** | Independent scaling, release and failure | Three things to deploy |
| Finer microservices (code generator, validation, stats and so on) | None at this size | Network calls and failure modes with nothing gained |

The rule used: **split only where scaling or failure isolation differs.** Code generation, for example, is a function call and not a service.

The three share the `links` data model. Strict microservice practice gives each service its own database, but here that would mean copying every link between stores and handling the lag. The schema is one small document, so sharing it is the cheaper coupling.

## Options for compute

| Option | For | Against |
|---|---|---|
| **Container Apps** | Scales on HTTP and on Event Hubs backlog, zone redundant at no extra charge, gradual rollouts, no cluster to run | Less control; per-request charge on the Consumption plan |
| AKS | Full control, best unit cost at high scale | A cluster to patch, upgrade and secure, for three stateless containers |
| App Service | Mature and simple | Weaker fit for a queue-driven worker |
| Functions | Little code for the worker | Cold starts on the redirect path; a second programming model |

## Decision

Three workloads on Container Apps. Redirect keeps at least 3 replicas, so it survives a zone loss and never starts cold.

The environment must be created with zone redundancy, a virtual network and workload profiles from the start: **zone redundancy cannot be turned on later.**

## Reconsider when

The per-request charge (about $4,000/month at the design target) exceeds the cost of dedicated profiles or of operating AKS.

Source: [Reliability in Azure Container Apps](https://learn.microsoft.com/azure/reliability/reliability-container-apps)
