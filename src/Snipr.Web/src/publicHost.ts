// Where short links live. That is not where this page is served from: see docs/adr/0010-web-ui.md.
export const publicHost = new URL(import.meta.env.VITE_PUBLIC_BASE_URL ?? 'http://localhost:5101').host;
