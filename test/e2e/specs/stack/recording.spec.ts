import { expect, test } from '@playwright/test';
import { APP, WORK_ROOT, HTTP_PORT } from '../../lib/env.ts';
import { raw } from '../../lib/http.ts';

test('only the top-level recorder can ask for microphone permission', async ({ page, context }) => {
  for (const path of ['/', '/studio', '/record.html/', '/record.js']) {
    const response = await raw({ url: APP + path });
    expect(response.headers['permissions-policy'], path).toContain('microphone=()');
  }
  const recording = await raw({ url: APP + '/record.html' });
  expect(recording.headers['permissions-policy']).toContain('microphone=(self)');
  expect(recording.headers['content-security-policy']).toContain("frame-ancestors 'none'");
  expect(recording.headers['content-security-policy']).toContain("connect-src 'none'");
  const elsewhere = await raw({ url: `http://shared.${WORK_ROOT}:${HTTP_PORT}/record.html` });
  expect(elsewhere.status).toBe(404);

  await context.addInitScript(() => {
    let attempts = 0;
    Object.defineProperty(navigator.mediaDevices, 'getUserMedia', {
      value: () => {
        document.documentElement.dataset.attempts = String(++attempts);
        return Promise.reject(new DOMException('Denied', 'NotAllowedError'));
      },
    });
  });
  await page.goto('/record.html');
  await expect(page.getByRole('button', { name: 'Start recording' })).toBeDisabled();
  await page.goto('/');
  const ready = page.waitForEvent('popup');
  await page.evaluate(() => { window.open('/record.html#' + crypto.randomUUID()); });
  const recorder = await ready;
  const start = recorder.getByRole('button', { name: 'Start recording' });
  await expect(start).toBeEnabled();
  await expect(recorder.locator('html')).not.toHaveAttribute('data-attempts');
  await start.click();
  await expect(recorder.getByRole('status')).toContainText('permission was denied');
  await expect(recorder.getByRole('status')).toContainText('import a file');
  await expect(recorder.locator('html')).toHaveAttribute('data-attempts', '1');
  // The window goes with the press, sometimes before Playwright has seen the press end.
  const closed = recorder.waitForEvent('close');
  await recorder.getByRole('button', { name: 'Cancel and close' }).click().catch(() => undefined);
  await closed;
});
