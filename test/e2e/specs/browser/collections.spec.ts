import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';
import { screenshot } from '../../lib/images.ts';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const colors = ['#d7263d', '#2f6fed', '#2fa84f', '#f7cb15'];
const card = (n: number, more = {}) => ({
  id: id(n), title: `Shelf ${n}`, introduction: 'Things to try.', visibility: 'public', mine: false, hidden: false,
  maker: null, color: colors[n % 4], cover: null, works: 2, kinds: ['game'], peek: [], ...more,
});
const works = [
  { id: id(901), slug: 'verse', title: 'Verse', artifact: { action: 'read', categories: ['poem'] } },
  { id: id(902), slug: 'seascape', title: 'Seascape', artifact: { action: 'view', categories: ['illustration'] } },
].map((work) => ({ ...work, kind: 'game', tags: [], description: '' }));

/** Sixty collections to look at. The first one is the person's own, which they can change. */
async function setup(page: Page) {
  const own = {
    ...card(1, { title: 'Quiet evenings', mine: true }), revision: 1, coverId: null, upload: null as object | null,
    items: works.map((work) => ({ work, note: null })),
  };
  const asked: string[] = [];
  let checks = 0;
  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const { pathname: path, searchParams: query } = new URL(request.url());
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/collections') {
      asked.push(query.toString());
      const found = [own, ...Array.from({ length: 59 }, (_, i) => card(i + 2))]
        .filter(({ title }) => title.toLowerCase().includes(query.get('q') ?? ''))
        .filter(({ color }) => !query.has('color') || color === '#2f6fed');
      const from = Number(query.get('cursor') ?? 0);
      return route.fulfill({ json: {
        items: found.slice(from, from + 24), nextCursor: found.length > from + 24 ? String(from + 24) : null,
        total: found.length, colors: ['red', 'yellow', 'green', 'blue'],
      } });
    }
    if (path === '/api/collections/resolve')
      return route.fulfill({ json: (request.postDataJSON() as string[]).map((one) => card(Number(one.slice(-4)))) });
    if (path === `/api/collections/${own.id}/cover`) {
      own.upload = { status: 'Pending' };
      return route.fulfill({ status: 202, json: own.upload });
    }
    if (path.endsWith('/cover/new/preview') || path.endsWith('/cover/new/full'))
      return route.fulfill({ contentType: 'image/png', body: Buffer.from(screenshot()) });
    if (path === `/api/collections/${own.id}`) {
      if (request.method() === 'PUT') {
        const { title, color } = request.postDataJSON() as { title: string; color: string };
        Object.assign(own, { title, color, revision: own.revision + 1 });
        return route.fulfill({ json: { revision: own.revision } });
      }
      if (own.upload && ++checks > 1) {
        const at = `/api/collections/${own.id}/cover/new/`;
        Object.assign(own, { upload: null, cover: { url: at + 'preview', fullUrl: at + 'full', alt: 'A lamp', uploaded: true } });
      }
      return route.fulfill({ json: own });
    }
    return route.fulfill({ json: [] });
  });
  return asked;
}

const cards = (page: Page) => page.locator('app-collection-card');
/** How many cards fit next to each other. */
const columns = (page: Page) => page.locator('.collection-tiles').first().evaluate((grid) =>
  getComputedStyle(grid).gridTemplateColumns.split(' ').length);

test('collections are a grid to search, sort by color, shuffle and save from', async ({ page }) => {
  const asked = await setup(page);
  await page.goto('/collections');
  await expect(page.getByText('60 collections')).toBeVisible();
  expect(await columns(page)).toBeGreaterThanOrEqual(4);

  await page.getByRole('button', { name: 'More collections' }).click();
  await expect(cards(page)).toHaveCount(48);

  await page.getByRole('navigation', { name: 'Color' }).getByRole('link', { name: 'Blue' }).click();
  await expect(page.getByText('15 collections')).toBeVisible();
  await page.getByRole('searchbox').fill('shelf 5');
  await expect(page.getByText('3 collections')).toBeVisible();
  await expect(page).toHaveURL(/color=blue&q=shelf%205$/);

  await page.getByRole('button', { name: 'Shuffle' }).click();
  await expect.poll(() => asked.at(-1)).toContain('sort=shuffle');
  await page.getByRole('button', { name: 'Shuffle' }).click();
  await expect.poll(() => asked.filter((query) => query.includes('sort=shuffle')).length).toBe(2);

  await page.getByRole('button', { name: 'Save Shelf 5', exact: true }).click();
  // What is saved has a page of its own, which a visitor reaches from the bar.
  await expect(page.getByRole('main').getByRole('link', { name: 'Saved' })).toHaveCount(0);
  await page.getByRole('banner').getByRole('link', { name: 'Saved' }).click();
  await expect(page).toHaveURL(/\/saved$/);
  await expect(page.getByRole('heading', { name: 'Shelf 5', exact: true })).toBeVisible();
  await page.reload();
  await page.getByRole('button', { name: 'Remove bookmark for Shelf 5' }).click();
  await expect(cards(page)).toHaveCount(0);
});

test('on a phone two of them fit in a row, and nothing is wider than the page', async ({ page }) => {
  await setup(page);
  await signedIn(page);
  await page.setViewportSize({ width: 320, height: 780 });
  for (const path of ['/collections', `/collections/${id(1)}`, `/collections/${id(1)}/edit`, '/collections/new', '/saved']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(page.getByText(/^Loading/)).toHaveCount(0);
    for (const width of [320, 390]) {
      await page.setViewportSize({ width, height: 780 });
      if (path === '/collections') expect(await columns(page)).toBe(2);
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${path} at ${width}`).toBe(0);
    }
  }
});

test('an owner gives a collection a cover and a color, and finds both on the way back', async ({ page }) => {
  await signedIn(page);
  await setup(page);
  await page.goto('/collections');
  await page.getByRole('link', { name: 'Quiet evenings' }).click();
  for (const work of works)
    await expect(page.getByRole('link', { name: work.title })).toHaveAttribute('href', '/artifacts/' + work.id);
  await page.getByRole('link', { name: 'Edit collection' }).click();
  await page.getByRole('textbox', { name: 'Title' }).fill('Loud mornings');
  await page.getByLabel('Choose a picture').setInputFiles({ name: 'lamp.png', mimeType: 'image/png', buffer: Buffer.from(screenshot()) });
  await page.getByLabel('Your own').fill('#123456');
  const preview = page.locator('.collection-preview .collection-card');
  await expect(preview).toHaveCSS('background-color', 'rgb(18, 52, 86)');
  await expect(preview.locator('img')).toHaveJSProperty('complete', true);
  // Saving is in reach from the start.
  await expect(page.getByRole('button', { name: 'Save collection' })).toBeInViewport({ ratio: 1 });
  await page.getByRole('button', { name: 'Save collection' }).click();

  await expect(page.getByRole('heading', { name: 'Loud mornings', level: 1 })).toBeVisible();
  await expect(page.getByText('The new cover is being checked')).toBeVisible();
  await expect(page.getByRole('img', { name: 'A lamp' })).toBeVisible();
  await expect(page.getByText('The new cover is being checked')).toHaveCount(0);

  // The editor is no longer in the history, and the list knows what changed.
  await page.goBack();
  await expect(page).toHaveURL(/\/collections$/);
  await expect(page.getByRole('link', { name: 'Loud mornings' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Quiet evenings' })).toHaveCount(0);
});
