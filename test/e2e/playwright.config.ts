// End-to-end tests against the compose stack (README.md). One worker: the scenarios share one stack, its rate limits
// and the stand-in's state.
import { defineConfig, devices } from '@playwright/test';
import { APP } from './lib/env.ts';

const browsers = (process.env['E2E_BROWSERS'] ?? '')
  .split(',')
  .map((name) => name.trim())
  .filter(Boolean)
  .map((name) => {
    if (name !== 'firefox') throw new Error(`E2E_BROWSERS: unknown browser ${name} (firefox)`);
    return 'firefox' as const;
  });

export default defineConfig({
  testDir: './specs/stack',
  globalTeardown: './lib/server-errors.ts',
  workers: 1,
  fullyParallel: false,
  forbidOnly: !!process.env['CI'],
  retries: 0,
  timeout: 180_000,
  expect: { timeout: 15_000 },
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: APP,
    headless: true,
    viewport: { width: 1280, height: 900 },
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
  },
  projects: [
    {
      name: 'chromium',
      outputDir: './test-results/chromium',
      use: { launchOptions: { executablePath: process.env['BROWSER_EXECUTABLE'] } },
    },
    // E2E_BROWSERS=firefox: every spec again in Firefox. Chromium stays the default. WebKit isn't offered: it doesn't
    // load the stack's plain-HTTP work origins (the work frame gets the delivery's 404), which production serves over
    // HTTPS.
    ...browsers.map((browser) => ({
      name: browser,
      outputDir: `./test-results/${browser}`,
      use: { ...devices['Desktop Firefox'], browserName: browser, viewport: { width: 1280, height: 900 } },
    })),
  ],
});
