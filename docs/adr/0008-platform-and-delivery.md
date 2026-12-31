# 0008: .NET 10, Aspire, Bicep, GitHub Actions

**Status:** Accepted

| Choice | Why | Alternative and why not |
|---|---|---|
| **.NET 10** | The current long-term support release, supported to November 2028 | .NET 11 is out, but it is a standard-term release that ends in the same month, so it offers no longer support |
| **Minimal APIs** | Three endpoints; little per-request overhead | Controllers add structure this does not need |
| **Aspire 17** | One command starts every service and emulator, with traces and logs in a dashboard | Docker Compose works, but we would wire up telemetry and connection settings ourselves |
| **Bicep** | Native to Azure, no state file to store and protect | Terraform is better across clouds, which we do not need |
| **Images built by the .NET SDK**, on the "chiseled" Ubuntu base | No Dockerfiles to maintain. The base has no shell or package manager and does not run as root, so there is less to patch and to attack | Dockerfiles give full control, which three plain ASP.NET Core services do not need. The smaller chiseled base has no culture data, and then encodes some international domain names wrongly, so those links would lead nowhere |
| **GitHub Actions with OIDC** | Short-lived sign-in, no stored cloud secret | A stored service principal secret can leak and must be rotated |
| **GitHub Flow with merge commits** | Only the latest `main` is released and no older version is maintained, so one permanent branch is enough. Merge commits keep each small commit for `git bisect` | A `development` branch adds a second branch to keep in sync. A branch per environment lets what is deployed drift from what was tested |
| **xUnit v3 on Microsoft.Testing.Platform** | Current versions; fewer packages than the older runner | |

## Releasing

A release is started by hand and approved, because it costs money. [`docs/deployment.md`](../deployment.md) lists the steps.

- **Only redirects move gradually.** They are the critical path, so a new version is tested without traffic, then gets 10%, then everything, and goes back automatically when it fails. Links and the worker switch at once when the new version is ready. A faulty one harms no redirect, and moving them gradually would double the steps.
- **The gradual step says little while traffic is low.** The workflow adds 240 requests of its own, all for one link, so there is always something to measure. A fault that only affects other links goes unseen until there is real traffic.
- **The workflow undoes a failed release, not the script that makes it.** GitHub kills a cancelled script before it can clean up.
- **The rollback is tested in CI**, against fake commands. That proves the order of the steps, not that Azure accepts them.
- **GitHub signs in as an identity that cannot hand out roles or change the database.** It can still replace the services, so whoever can release can read and change the links. The approval on the `production` environment protects that.
- **The platform is created by hand.** It needs permission to hand out roles, which is too much to give to a public repository for something done rarely.

## Local development must never touch Azure

Aspire can create real Azure resources with whatever Azure login it finds on the machine. Every Azure dependency in the app host must therefore run as an emulator or container (`RunAsEmulator`, `RunAsContainer`). Emulators exist for Cosmos DB and Event Hubs.

The Linux Cosmos DB emulator supports a subset of features in gateway mode and does not enforce authentication. It proves behaviour but not latency, cost, indexing or access control. Those can only be checked in Azure.

Tests start their own emulator with Testcontainers, pinned to one build so that an emulator release cannot break an unrelated change.

## Changes from the Aspire template

- **`Microsoft.NET.Sdk` with `AddDotnetProject`** instead of `Aspire.AppHost.Sdk` with `AddProject<T>`, which Aspire 17 marks obsolete.
- **Service discovery and HTTP resilience removed.** The services never call each other over HTTP. Timeouts and retries belong on the Cosmos DB and Event Hubs clients.
- **Health endpoints enabled in every environment.** The template exposes them only in development, but the platform probes them in production.
- **The Cosmos DB readiness check is disabled.** Every replica shares the database, so an outage would remove all of them at once, and restarting or removing them does not bring the database back.
- **`nuget.config` clears inherited feeds**, so the build does not depend on what a developer's machine has configured.
- **YamlDotNet is pinned** to a patched version, because the one Aspire brings in has a known high-severity vulnerability.

Sources: [.NET support](https://learn.microsoft.com/dotnet/core/releases-and-support), [Cosmos DB emulator](https://learn.microsoft.com/azure/cosmos-db/emulator-linux)
