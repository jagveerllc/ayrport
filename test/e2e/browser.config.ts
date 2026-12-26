// Production JS and CSS against per-test API responses, independently of Compose.
import { defineConfig } from '@playwright/test';

const baseURL = 'http://127.0.0.1:' + (process.env.BROWSER_PORT || '18074');

export default defineConfig({
  testDir: './specs/browser',
  forbidOnly: !!process.env.CI,
  workers: 1,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  reporter: 'list',
  outputDir: './test-results/browser',
  webServer: { command: 'node browser-server.mjs', url: baseURL },
  use: {
    baseURL,
    launchOptions: { executablePath: process.env.BROWSER_EXECUTABLE },
    screenshot: 'only-on-failure',
    trace: 'retain-on-failure',
  },
});
