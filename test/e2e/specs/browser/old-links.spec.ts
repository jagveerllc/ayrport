// The app's own answer to an old address. From outside, the web server gives it first (specs/stack/publish.spec.ts).
import { expect, test } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';
import { oldLinks } from '../../lib/old-links.ts';

test('every old address leads to the titles that are like it', async ({ page }) => {
  await page.route('**/api/**', (route) => {
    const { pathname } = new URL(route.request().url());
    if (pathname === '/api/config') return route.fulfill({ json: config() });
    if (pathname === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (pathname === '/api/works') return route.fulfill({ json: { items: [], nextCursor: null } });
    return route.fulfill({ json: [] });
  });
  for (const [to, addresses] of Object.entries(oldLinks))
    for (const from of addresses) {
      await page.goto(from);
      await expect(page.getByTestId('catalog-title'), from).toBeVisible();
      await expect(page, from).toHaveURL(to);
    }
});
