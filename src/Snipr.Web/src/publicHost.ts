// Where short links live. That is not where this page is served from: see docs/adr/0010-web-ui.md.
const address = document.querySelector<HTMLMetaElement>('meta[name="public-base-url"]')!.content;
export const publicHost = new URL(address).host;
