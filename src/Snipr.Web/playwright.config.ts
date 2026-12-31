import { defineConfig } from '@playwright/test';

const running = process.env.SNIPR_URL;

export default defineConfig({
  testDir: 'tests',
  testMatch: running ? 'real.spec.ts' : 'screens.spec.ts',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  reporter: 'list',
  use: {
    baseURL: running ?? 'http://localhost:4173',
    // The installed browser, so that neither CI nor a developer has to download one.
    channel: 'chrome',
    timezoneId: 'Europe/Stockholm',
    trace: 'retain-on-failure',
  },
  webServer: running
    ? undefined
    : {
        command: 'npm run build && npm run preview -- --strictPort',
        url: 'http://localhost:4173',
        env: { VITE_PUBLIC_BASE_URL: 'http://sho.rt' },
      },
});
