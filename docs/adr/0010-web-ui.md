# 0010: A static React app on its own hostname

**Status:** Accepted

## Problem

Creating links and reading statistics takes `curl`. People need two screens: one to make a link, one to see its clicks. They must not add risk or work to the redirect path.

## Decision

| Choice | Why | Alternative and why not |
|---|---|---|
| **React and Vite, built to static files** | Two screens behind no login need no server. Files on a CDN have nothing to scale or keep running | Next.js and Blazor Server add a server to operate. Blazor WebAssembly keeps everything in C# but downloads much more |
| **Material UI with our own Material 3 theme** | Accessible fields, tabs and tables that we do not have to build. MIT licensed | Google's Material Web components are Material 3 but in maintenance mode. Material UI follows Material 2, so `theme.ts` maps the Material 3 colours, shapes and type onto it |
| **MUI X Charts** (free edition) | One bar chart with tooltips and keyboard support, in the same theme | Drawing it ourselves means owning axes, tooltips and resizing |
| **No router, state library or date picker** | Two pages with ordinary links, and forms the browser already handles | Add a router when pages share state that a reload would lose |

**The app has its own hostname**, such as `app.` in front of the domain, not the one short links use. A code can be any 4 to 32 letters, so on a shared host a page called `/clicks` would take the short link `/clicks`, and every new page could break an existing link. It also keeps the UI's traffic away from the redirect service.

**The browser calls `/api` on the app's own host.** Vite forwards it to the Links service locally, and Front Door will do so in Azure. The API therefore needs no CORS rules.

**The API holds the validation rules.** The form shows its messages instead of checking for itself, so the two cannot disagree about what is allowed. The price is a request to find a mistake. Only the hint under the custom ending repeats a rule.

**A retry reuses its `Idempotency-Key`** for as long as the form is unchanged. If a link was created but the reply was lost, trying again returns that link.

## Testing

- `tests/screens.spec.ts` runs in CI. It uses a real browser with faked API replies, which makes failures such as a rate limit or a lost connection easy to provoke. It also checks accessibility and a phone-sized screen.
- `tests/real.spec.ts` creates a link, follows it and waits for the click, against the running app. It is run by hand, because it needs every service and emulator. **A change to the API that breaks the UI is therefore not caught by CI.**

## Consequences

- A second toolchain (Node, npm) with its own packages to keep updated.
- Anyone who can open the app can create links. That was already true of the API; the limits are in [ADR 0007](0007-edge-and-abuse-protection.md).
- Where the files are hosted in Azure is decided in phase 5, together with the rest of the infrastructure.

Sources: [Material UI](https://mui.com/material-ui/getting-started/), [Material 3](https://m3.material.io/), [Material Web status](https://github.com/material-components/material-web)
