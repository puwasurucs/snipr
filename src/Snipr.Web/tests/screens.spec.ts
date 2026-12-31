import AxeBuilder from '@axe-core/playwright';
import { expect, type Page, test } from '@playwright/test';

const LINKS = '**/api/links';
const STATS = '**/api/links/*/stats';
const created = { code: 'launch', shortUrl: 'http://sho.rt/launch', url: 'https://example.com/long', expiresAt: null };

test('creates a link and copies it', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  let sent: unknown;
  await page.route(LINKS, (route) => {
    sent = route.request().postDataJSON();
    return route.fulfill({ status: 201, json: { ...created, expiresAt: '2027-03-01T22:59:59Z' } });
  });

  await page.goto('/');
  await page.getByLabel('Long link').fill('https://example.com/long');
  await page.getByLabel('Custom ending').fill('launch');
  await page.getByLabel('Last day it works').fill('2027-03-01');
  await page.getByRole('button', { name: 'Shorten link' }).click();

  await expect(page.getByRole('heading', { name: 'Your short link is ready' })).toBeFocused();
  await expect(page.getByText('until the end of 1 March 2027')).toBeVisible();
  // The last second of the day in Stockholm, not in UTC.
  expect(sent).toEqual({ url: 'https://example.com/long', alias: 'launch', expiresAt: '2027-03-01T22:59:59.000Z' });

  await page.getByRole('button', { name: 'Copy link' }).click();
  await expect(page.getByText('Link copied')).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe('http://sho.rt/launch');
  await expectAccessible(page);
});

test('leaves out the optional fields when they are empty', async ({ page }) => {
  let sent: unknown;
  await page.route(LINKS, (route) => {
    sent = route.request().postDataJSON();
    return route.fulfill({ status: 201, json: created });
  });

  await page.goto('/');
  await submit(page);

  await expect(page.getByText('sho.rt/launch')).toBeVisible();
  expect(sent).toEqual({ url: 'https://example.com/long' });
});

test('shows each problem at its field and keeps what was typed', async ({ page }) => {
  await page.route(LINKS, (route) =>
    route.fulfill({
      status: 400,
      contentType: 'application/problem+json',
      json: { errors: { alias: ['Too short.'], expiresAt: ['Must be in the future.'] } },
    }),
  );

  await page.goto('/');
  await page.getByLabel('Custom ending').fill('ab');
  await submit(page);

  await expect(page.getByLabel('Custom ending')).toBeFocused();
  await expect(page.getByLabel('Custom ending')).toHaveAccessibleDescription('Too short.');
  await expect(page.getByLabel('Last day it works')).toHaveAccessibleDescription('Must be in the future.');
  await expect(page.getByLabel('Long link')).toHaveValue('https://example.com/long');
  await expectAccessible(page);
});

test('does not turn a half-filled date into a link that never expires', async ({ page }) => {
  let isSent = false;
  await page.route(LINKS, (route) => {
    isSent = true;
    return route.fulfill({ status: 201, json: created });
  });

  await page.goto('/');
  await page.getByLabel('Last day it works').focus();
  await page.keyboard.type('03');
  await submit(page);

  await expect(page.getByLabel('Last day it works')).toHaveAccessibleDescription(/whole date/);
  expect(isSent).toBe(false);
});

test('says so when a page can’t be loaded', async ({ page }) => {
  await page.route('**/ClicksPage*.js', (route) => route.abort());

  await page.goto('/');
  await page.getByRole('link', { name: 'Clicks' }).click();

  await expect(page.getByRole('alert')).toContainText('couldn’t be loaded');
});

test('says when the ending is taken', async ({ page }) => {
  await page.route(LINKS, (route) => route.fulfill({ status: 409, json: {} }));

  await page.goto('/');
  await submit(page);

  await expect(page.getByLabel('Custom ending')).toHaveAccessibleDescription(/already taken/);
});

test('says how long to wait after too many links', async ({ page }) => {
  await page.route(LINKS, (route) => route.fulfill({ status: 429, headers: { 'Retry-After': '40' } }));

  await page.goto('/');
  await submit(page);

  await expect(page.getByRole('alert')).toContainText('Try again in 40 seconds');
  await expectAccessible(page);
});

test('retries with the same key, and uses a new one for a different link', async ({ page }) => {
  const keys: (string | undefined)[] = [];
  await page.route(LINKS, (route) => {
    keys.push(route.request().headers()['idempotency-key']);
    return route.abort();
  });

  await page.goto('/');
  for (const url of ['https://example.com/a', 'https://example.com/a', 'https://example.com/b']) {
    await submit(page, url);
    await expect(page.getByRole('alert')).toContainText('can’t be reached');
    await expect(page.getByRole('button', { name: 'Shorten link' })).toBeEnabled();
  }

  expect(keys[0]).toBeTruthy();
  expect(keys[1]).toBe(keys[0]);
  expect(keys[2]).not.toBe(keys[0]);
});

test('finds a pasted link and shows every day, also those without clicks', async ({ page }) => {
  await page.clock.setFixedTime('2026-12-31T12:00:00Z');
  const asked: string[] = [];
  await page.route(STATS, (route) => {
    asked.push(new URL(route.request().url()).pathname);
    return route.fulfill({
      json: {
        code: 'launch',
        from: '2026-12-28',
        clicks: 1204,
        days: [
          { day: '2026-12-29', clicks: 1100 },
          { day: '2026-12-31', clicks: 104 },
        ],
      },
    });
  });

  await page.goto('/clicks');
  await page.getByLabel('Short link or its ending').fill('http://sho.rt/launch?x=1');
  await page.getByRole('button', { name: 'See clicks' }).click();

  await expect(page.getByRole('heading', { name: 'sho.rt/launch' })).toBeVisible();
  await expect(page.getByText(/^1,204 clicks, 28\s–\s31 December$/)).toBeVisible();
  expect(new Set(asked)).toEqual(new Set(['/api/links/launch/stats']));

  await page.getByRole('button', { name: 'Show the numbers' }).click();
  await expect(page.getByRole('row')).toHaveText([
    'DayClicks',
    '31 December104',
    '30 December0',
    '29 December1,100',
    '28 December0',
  ]);
  await expectAccessible(page);
});

test('shows new clicks after a refresh', async ({ page }) => {
  let clicks = 0;
  await page.route(STATS, (route) => {
    const days = clicks ? [{ day: '2026-12-28', clicks }] : [];
    return route.fulfill({ json: { code: 'launch', from: '2026-12-28', clicks, days } });
  });

  await page.goto('/clicks?code=launch');
  await expect(page.getByRole('heading', { name: 'No clicks on sho.rt/launch in the last 30 days' })).toBeVisible();
  await expectAccessible(page);

  clicks = 1;
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.getByText('1 click', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Refresh' })).toBeFocused();
});

test('tells an unknown link apart from a failure', async ({ page }) => {
  let status = 503;
  await page.route(STATS, (route) => route.fulfill({ status }));

  await page.goto('/clicks?code=Launch');
  await expect(page.getByRole('heading', { name: 'can’t be loaded right now' })).toBeVisible();

  status = 404;
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.getByRole('heading', { name: 'No link ends in “Launch”' })).toBeVisible();
});

test('fits a phone', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await page.route(STATS, (route) =>
    route.fulfill({
      json: { code: 'a'.repeat(32), from: '2026-12-02', clicks: 5, days: [{ day: '2026-12-31', clicks: 5 }] },
    }),
  );

  for (const path of ['/', '/clicks?code=launch']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
  }
});

async function submit(page: Page, url = 'https://example.com/long') {
  await page.getByLabel('Long link').fill(url);
  await page.getByRole('button', { name: 'Shorten link' }).click();
}

async function expectAccessible(page: Page) {
  // Text that is still fading in has too little contrast for a moment.
  await page.evaluate(() => Promise.allSettled(document.getAnimations().map((animation) => animation.finished)));
  expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
}
