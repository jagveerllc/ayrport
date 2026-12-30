import { chromium, expect } from '../../test/e2e/node_modules/@playwright/test/index.mjs';
import { fileURLToPath } from 'node:url';

const browser = await chromium.launch({ executablePath: process.env.BROWSER_EXECUTABLE });
try {
  for (const width of [320, 1200]) {
    const page = await browser.newPage({ viewport: { width, height: 768 }, reducedMotion: 'reduce' });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', route => {
      const { origin, pathname } = new URL(route.request().url());
      if (origin !== 'https://player.test' || !/^\/(coast-gallery|orbit-studio)\/[a-z.]+$/.test(pathname)) {
        errors.push(pathname);
        return route.abort();
      }
      return route.fulfill({ path: fileURLToPath(new URL('../../examples/artifacts' + pathname, import.meta.url)) });
    });
    const fits = () => expect.poll(() => page.evaluate(() => document.body.scrollWidth)).toBeLessThanOrEqual(width);
    await page.goto('https://player.test/coast-gallery/index.html');
    await fits();
    await page.keyboard.press('ArrowLeft');
    await expect(page.locator('#name')).toHaveText('The narrows');
    await page.getByRole('button', { name: 'The keeper' }).click();
    await expect(page.locator('#print')).toHaveAttribute('src', 'beacon.svg');
    await page.evaluate(() => Promise.all([...document.images].map(image => image.decode())));
    await page.getByRole('button', { name: 'Next print' }).click();
    await expect(page.locator('#number')).toHaveText('03 / 03');
    await page.goto('https://player.test/orbit-studio/index.html');
    await fits();
    const probe = page.locator('#probe');
    const position = await probe.getAttribute('transform');
    await page.getByRole('button', { name: 'Play' }).click();
    await expect(probe).not.toHaveAttribute('transform', position);
    await page.getByRole('button', { name: 'Slingshot' }).click();
    await expect(page.locator('#position')).toHaveValue('6');
    await expect(page.locator('#chapter')).toHaveText('Slingshot');
    await expect(page.locator('#play')).toHaveText('Play');
    await page.locator('#position').press('End');
    await expect(page.locator('#play')).toHaveText('Replay');
    expect(errors).toEqual([]);
    await page.close();
  }
} finally {
  await browser.close();
}
