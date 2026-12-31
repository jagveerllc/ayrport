import { expect, test } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';

test('a visitor finds what they saved and the categories in every language, on a small phone', async ({ browser }) => {
  for (const [locale, categories] of Object.entries({
    'en-US': ['Game', 'Story', 'Music', 'Illustration', 'Animation', 'Poem', 'Film'],
    'de-DE': ['Spiel', 'Geschichte', 'Musik', 'Illustration', 'Animation', 'Gedicht', 'Film'],
    'es-ES': ['Juego', 'Historia', 'Música', 'Ilustración', 'Animación', 'Poema', 'Película'],
    'fr-FR': ['Jeu', 'Histoire', 'Musique', 'Illustration', 'Animation', 'Poème', 'Film'],
  })) {
    const context = await browser.newContext({ locale, viewport: { width: 320, height: 600 } });
    const page = await context.newPage();
    await page.route('**/api/**', (route) => {
      const { pathname } = new URL(route.request().url());
      if (pathname === '/api/config') return route.fulfill({ json: config({ labeled: false }) });
      if (pathname === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
      if (pathname === '/api/games') return route.fulfill({ json: { items: [], nextCursor: null } });
      return route.fulfill({ json: [] });
    });
    await page.goto('/artifacts');
    for (const name of categories)
      await expect(page.getByRole('button', { name, exact: true }), locale).toBeVisible();
    const bar = page.getByRole('banner');
    const brand = bar.getByRole('link', { name: 'Ayrport' });
    await expect(brand).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth), locale).toBe(320);
    await bar.getByTestId('to-saved').click();
    await expect(page).toHaveURL('/saved');
    // The name is there once it fits.
    await page.setViewportSize({ width: 430, height: 600 });
    expect((await brand.boundingBox())!.width, locale).toBeGreaterThan(110);
    await context.close();
  }
});
