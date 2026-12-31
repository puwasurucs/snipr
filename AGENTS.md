# Snipr

URL shortener for learning system design and Azure. Design it as a real production system. The owner is an experienced .NET developer: skip C# basics and explain architecture, trade-offs and Azure.

Read before changing anything: `docs/architecture.md`, `docs/adr/`, `docs/roadmap.md`.

## Hard rules

- **Never deploy to Azure or create, change or query Azure resources** without the owner's explicit approval and a monthly cost estimate. Never use an Azure login just because it is present on the machine. This covers `az`, `azd`, `aspire deploy`/`publish` and Azure MCP tools.
- **Every Azure resource in the app host uses `RunAsEmulator` or `RunAsContainer`.** Otherwise Aspire can provision real resources with the ambient login.
- **Everything runs locally without an Azure subscription.**
- **One phase at a time.** Stop for review after each. Then explain what was built, why, and what breaks first at 10x load.
- **No secrets in the repository.** It is public.
- This is a personal repository under `puwasurucs`. Never move it to, or link it with, an organisation.

## Commands

```bash
dotnet build
dotnet test                         # needs Docker; starts Cosmos DB, Event Hubs and Blob Storage emulators
dotnet format --verify-no-changes   # CI fails on formatting
dotnet run --project src/Snipr.AppHost

# In src/Snipr.Web, after npm ci
npm run lint && npm test                    # starts its own server, with faked API replies
SNIPR_URL=http://localhost:5100 npm test    # against the running app; run it when the API or the UI changes
```

`dotnet test` uses Microsoft.Testing.Platform (set in `global.json`), so VSTest options such as `--filter` do not apply. Use `--filter-class` or `--filter-method`.

Load tests, and the baseline to compare changes to the redirect path with: `docs/load-tests.md`.

## Design rules

- Nothing optional may block or fail a redirect. Event Hubs is optional; Cosmos DB is not. There is no cache, on purpose: see `docs/adr/0004-caching.md` before adding one.
- Redirect, Links and the analytics worker never call each other over HTTP.
- Every remote call has a timeout. Retry at one layer only, with jitter.
- Liveness checks never test a dependency.
- Writes and event handling are idempotent.
- Never log or store client IP addresses. Never use short codes as metric labels.
- Justify each new component or package by a requirement. Prefer the platform and what is already installed.

## Conventions

- Warnings are errors. Package vulnerabilities stay visible as warnings: fix them, do not suppress them.
- Container settings (partition key, TTL, indexing) are defined once, in `src/Snipr.Data/LinkDatabase.cs`. The app host and the tests both use them. The Bicep templates read `infra/data.json`; when a test says it differs, copy the content it prints.
- Compiling Bicep (`bicep build`) needs no login. CI fails on any warning. `what-if` and `validate` contact Azure, so they need approval. So does starting the `Deploy` workflow. Only the owner approves its run on GitHub; never approve it for them, and never loosen the `production` environment.
- Tests: xUnit v3 with `Assert`, named `Should_Outcome_When_Condition`. Use Testcontainers or emulators for storage behaviour, not mocks.
- Web app: take colours, shapes and type sizes from `src/Snipr.Web/src/theme.ts`, and let the API validate. See `docs/adr/0010-web-ui.md`.
- Integration tests share the one `SniprFixture`, because starting an emulator costs far more than a test. Give each test its own codes instead of cleaning up, never sleep, and start any further container in parallel with the others.
- The dashboard is `observability/snipr.json`. When a metric is renamed or added, change it there too; no test compares them. Grafana reads it at startup.
- Comments explain why, never what.
- A significant design change gets a new ADR, or an update to an existing one in the same pull request.
- Check current Microsoft documentation for versions and retirements before adding an Azure service or package.

## Branches

GitHub Flow; the reasons are in `docs/adr/0008-platform-and-delivery.md`.

- `main` is the only long-lived branch and must always work. Every change reaches it through a pull request with a green `build` check, with no bypass. GitHub blocks the merge if the branch is behind `main`: merge `main` into the branch and let `build` pass again.
- One short-lived branch per change, not per phase, created from the latest `main` and named `type/short-description` with a Conventional Commits type: `feat/click-buffer`.
- Merge commits only, so every branch commit stays in the history of `main`. Keep commits small, in Conventional Commits format, and each one building and passing tests: CI only checks the pull request as a whole.
- After the owner's review, tag the merge that completes a phase `phase-N`.
- The required check is the `build` job in `ci.yml`. Renaming that job blocks every merge until the `Protect main` ruleset is updated.
