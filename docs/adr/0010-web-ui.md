# 0010: A static React app, served by the Links service on its own hostname

**Status:** Accepted

## Problem

Creating links and reading statistics takes `curl`. People need two screens: one to make a link, one to see its clicks. They must not add risk or work to the redirect path.

## Decision

| Choice | Why | Alternative and why not |
|---|---|---|
| **React and Vite, built to static files** | Two screens behind no login need no server of their own | Next.js and Blazor Server add a server to operate. Blazor WebAssembly keeps everything in C# but downloads much more |
| **Material UI with our own Material 3 theme** | Accessible fields, tabs and tables that we do not have to build. MIT licensed | Google's Material Web components are Material 3 but in maintenance mode. Material UI follows Material 2, so `theme.ts` maps the Material 3 colours, shapes and type onto it |
| **MUI X Charts** (free edition) | One bar chart with tooltips and keyboard support, in the same theme | Drawing it ourselves means owning axes, tooltips and resizing |
| **No router, state library or date picker** | Two pages with ordinary links, and forms the browser already handles | Add a router when pages share state that a reload would lose |

**The app has its own hostname**, such as `app.` in front of the domain, not the one short links use. A code can be any 4 to 32 letters, so on a shared host a page called `/clicks` would take the short link `/clicks`, and every new page could break an existing link. It also keeps the UI's traffic away from the redirect service.

**The Links service serves the files in Azure.** They are part of its image, so the page and the API share one address without CORS rules or a proxy, and there is no extra resource to run or pay for. Locally Vite serves the page and forwards `/api` to Links.

| Alternative | Why not |
|---|---|
| Azure Static Web Apps | Microsoft's suggestion for React, with files close to users and its own releases. Forwarding `/api` to Links needs the $9/month plan and [does not work with a private network](https://learn.microsoft.com/azure/static-web-apps/apis-overview), which phase 7 introduces |
| Blob Storage | Cannot forward `/api`, so it needs Front Door, which only arrives in phase 7, or CORS rules |

**Links writes the public address into the page when it starts.** Building it in would need an image per environment, and then the image that was tested is not the one that is deployed.

**The API holds the validation rules.** The form shows its messages instead of checking for itself, so the two cannot disagree about what is allowed. The price is a request to find a mistake. Only the hint under the custom ending repeats a rule.

**A retry reuses its `Idempotency-Key`** for as long as the form is unchanged. If a link was created but the reply was lost, trying again returns that link.

## Testing

- `tests/screens.spec.ts` runs in CI. It uses a real browser with faked API replies, which makes failures such as a rate limit or a lost connection easy to provoke. It also checks accessibility and a phone-sized screen.
- `tests/real.spec.ts` creates a link, follows it and waits for the click, against the running app. It is run by hand, because it needs every service and emulator. **A change to the API that breaks the UI is therefore not caught by CI.**

## Consequences

- A second toolchain (Node, npm) with its own packages to keep updated.
- Anyone who can open the app can create links. That was already true of the API; the limits are in [ADR 0007](0007-edge-and-abuse-protection.md).
- **The page and the API are released together and fail together.** A text change redeploys the API. Without the API the page is of no use, and redirects are not affected.
- During a release, old and new replicas run side by side. A page from one can ask the other for a script it does not have, and then stays empty until it is reloaded.
- The files come from one region until Front Door caches them in phase 7.
- Move the files to Static Web Apps or Blob Storage if the app needs its own releases. Only the public address in the page has to be filled in another way.

Sources: [Material UI](https://mui.com/material-ui/getting-started/), [Material 3](https://m3.material.io/), [Material Web status](https://github.com/material-components/material-web)
