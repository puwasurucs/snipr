import { expect, test } from '@playwright/test';

// Runs against the real services, to catch what the faked replies in screens.spec.ts cannot: see docs/adr/0010-web-ui.md.
test('creates a link, follows it and sees the click', async ({ page, request }) => {
  test.setTimeout(150_000);
  const alias = `web-${Date.now()}`;

  await page.goto('/');
  await page.getByLabel('Long link').fill('example.com');
  await page.getByRole('button', { name: 'Shorten link' }).click();
  await expect(page.getByLabel('Long link')).toHaveAccessibleDescription(/starts with http/);

  await page.getByLabel('Long link').fill('https://example.com/');
  await page.getByLabel('Custom ending').fill(alias);
  await page.getByRole('button', { name: 'Shorten link' }).click();
  const shortLink = page.getByText(new RegExp(`/${alias}$`));
  await expect(shortLink).toBeVisible();

  const followed = await request.get(`${new URL(page.url()).protocol}//${await shortLink.innerText()}`, { maxRedirects: 0 });
  expect(followed.status()).toBe(302);
  expect(followed.headers().location).toBe('https://example.com/');

  await page.getByRole('link', { name: 'See clicks' }).click();
  await expect(page.getByRole('heading', { name: alias })).toBeVisible();
  await expect(async () => {
    await page.getByRole('button', { name: 'Refresh' }).click();
    await expect(page.getByText('1 click', { exact: true })).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 120_000, intervals: [5_000] });

  await page.goto('/');
  await page.getByLabel('Long link').fill('https://example.com/other');
  await page.getByLabel('Custom ending').fill(alias);
  await page.getByRole('button', { name: 'Shorten link' }).click();
  await expect(page.getByLabel('Custom ending')).toHaveAccessibleDescription(/already taken/);
});
