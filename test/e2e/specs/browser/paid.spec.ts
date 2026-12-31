// The listing and approved preview cards are public. Only a license opens the full artifact.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const marketplace = 'https://accounts.example.test/marketplace?product=ayrport&resource=';
const offer = (label: string, amount: number, kind = 'sale') => ({ label, kind, amount, currency: 'usd' });
const sale = 'listing-' + 'c'.repeat(32);
const tip = 'listing-' + 'd'.repeat(32);
const maker = { id: 'ws_1', kind: 'team', handle: 'tide-works', displayName: 'Tide Works' };
const details = {
  description: 'Sail a paper boat through a harbour that remembers every wave.', color: '#0b3d5c', maker, tags: [], likes: 12,
};

const profiles = [
  { id: 'waves', title: 'Waves', action: 'play', categories: ['game'], mode: 'challenge', amount: 500,
    line: 'Play · Game', sample: 'Try the harbour' },
  { id: 'harbour', title: 'Harbour', action: 'read', categories: ['story'], mode: 'excerpt', amount: 300,
    line: 'Read · Story', sample: 'Read the opening' },
  { id: 'tides', title: 'Tides', action: 'read', categories: ['poem'], mode: 'excerpt', amount: 100,
    line: 'Read · Poem', sample: 'The sea turns' },
  { id: 'prints', title: 'Prints', action: 'view', categories: ['picture'], mode: 'excerpt', amount: 900,
    line: 'View · Picture', sample: 'View the lighthouse' },
  { id: 'song', title: 'Low tide', action: 'listen', categories: ['music', 'ambient'], mode: 'excerpt', amount: 150,
    line: 'Listen · Music · Ambient', sample: 'Listen to the opening' },
];

const works = profiles.map(({ id, title, action, categories, amount }) => {
  const cover = {
    id: 'cover', kind: 'illustration', altText: 'A paper boat', public: true,
    renditions: Object.fromEntries(['full', 'thumb', 'preview'].map((name) =>
      [name, { url: `/api/works/${id}/media/cover/${name}`, width: 640, height: 360 }])),
  };
  const offers = [offer(title, amount)];
  if (id === 'waves') offers.push(offer('Every game of ours', 200, 'monthly'));
  return {
    ...details, id, slug: id, title, action, categories, public: true, download: false,
    file: {
      id: 'org.example.' + id, version: '1.2.0', fingerprint: '0'.repeat(64), bytes: 1_200_000, source: false, language: 'en',
      creators: [{ name: 'Tide Works', role: 'author' }], cover: { alt: 'A paper boat' },
      content: { audience: 'everyone', notes: [] }, accessibility: { features: [], hazards: ['none'], controls: [] },
      display: id === 'waves' ? { howTo: 'Steer with the arrow keys.' } : {},
    },
    media: { gallery: [cover] },
    purchase: { url: marketplace + id + (id === 'tides' ? '&offer=' + sale : ''), offers },
    tip: id === 'tides' ? { url: marketplace + id + '&offer=' + tip, offers: [offer(title, 200, 'tip')] } : null,
  };
});

async function open(page: Page): Promise<string[]> {
  const asked: string[] = [];
  await page.route('**/api/**', (route) => {
    const { pathname, searchParams } = new URL(route.request().url());
    asked.push(`${route.request().method()} ${pathname}`);
    if (pathname === '/api/config') return route.fulfill({ json: config() });
    if (pathname === '/api/works')
      return route.fulfill({ json: { items: searchParams.has('featured') ? [] : works, nextCursor: null } });
    if (pathname === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    const title = works.find(({ id }) => ['/api/works/', '/api/makers/tide-works/works/'].some((at) => pathname === at + id));
    if (title) return route.fulfill({ json: title });
    const preview = profiles.find(({ id }) => pathname === `/api/works/${id}/previews`);
    if (preview) return route.fulfill({ json: [{
      workId: preview.id, previewId: 'free-key', preview: 'free', mode: preview.mode,
      title: preview.sample, workTitle: preview.title, workSlug: preview.id, maker, seconds: 20,
      continueAt: preview.action === 'read' ? 'opening' : null,
      objective: preview.mode === 'challenge' ? 'Sail through the harbour gates.' : '',
    }] });
    if (pathname.includes('/media/cover/'))
      return route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 9"><path fill="#f2b705" d="M0 0h16v9H0z"/><path fill="#fff" d="m3 6 5-4 5 4z"/></svg>' });
    if (pathname === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-22', challenge: null } });
    return route.fulfill({ json: [] });
  });
  return asked;
}

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(violations.filter(({ impact }) => impact === 'serious' || impact === 'critical')).toEqual([]);
}

function onlyPublicRequests(asked: string[]) {
  expect(asked.filter((url) => /\/(comments|scores|achievements|cards|audio|launch|files|source|releases|saves)\b/.test(url))).toEqual([]);
  expect(asked.filter((url) => url.includes('/api/works/') &&
    !/^GET \/api\/works\/[^/]+(\/(previews|similar|media\/cover\/(full|preview|thumb)))?$/.test(url))).toEqual([]);
}

for (const { id, title, categories, sample, amount } of profiles) {
  const path = '/u/tide-works/' + id;

  test(`${path} shows a guest the price and preview, and a signed-in person where to buy it`, async ({ page, browser }) => {
    const asked = await open(page);
    await page.goto(path);
    const prices = id === 'waves' ? ['Waves $5.00 plus tax', 'Every game of ours $2.00 per month plus tax']
      : ['$' + (amount / 100).toFixed(2) + ' plus tax'];
    await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
    await expect(page.getByTestId('prices').getByRole('listitem')).toHaveText(prices);
    await expect(page.getByText(details.description).first()).toBeAttached();
    if (id === 'waves') await expect(page.getByTestId('work-controls')).toHaveText('Steer with the arrow keys.');
    for (const category of categories)
      await expect(page.getByTestId('work-tags').locator(`a[href="/artifacts?category=${category}"]`)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Sign in to buy' })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Free previews' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Open ' + sample })).toHaveAttribute('href', `/explore?work=${id}&preview=free`);
    await expect(page.getByRole('img', { name: 'A paper boat' })).toBeVisible();
    await expect(page.getByTestId('play')).toHaveCount(0);
    await expect(page.getByTestId('work-like')).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Full screen' })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Download' })).toHaveCount(0);
    await passesAxe(page);
    onlyPublicRequests(asked);

    const context = await browser.newContext({ viewport: { width: 320, height: 640 } });
    const phone = await context.newPage();
    await signedIn(phone);
    const mobileRequests = await open(phone);
    await phone.goto(path);
    const buy = phone.getByRole('link', { name: 'Buy', exact: true });
    await expect(buy).toBeVisible();
    const link = new URL((await buy.getAttribute('href'))!);
    expect(link.origin + link.pathname).toBe('https://accounts.example.test/marketplace');
    expect(link.searchParams.get('resource')).toBe(id);
    expect(link.searchParams.get('return')).toContain(path);
    await expect(phone.getByTestId('play')).toHaveCount(0);
    expect(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await passesAxe(phone);
    onlyPublicRequests(mobileRequests);
    await context.close();
  });
}

test('a paid artifact separates the license from the optional tip and keeps its preview free', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await signedIn(page);
  const asked = await open(page);
  await page.goto('/u/tide-works/tides');
  await expect(page.getByRole('link', { name: 'Open The sea turns' })).toHaveAttribute('href', '/explore?work=tides&preview=free');
  await expect(page.getByText(/personal, nontransferable license/)).toBeVisible();
  const link = (name: string) => page.getByRole('link', { name, exact: true }).getAttribute('href');
  expect(new URL((await link('Buy'))!).searchParams.get('offer')).toBe(sale);
  expect(new URL((await link('Tip the creator $2.00'))!).searchParams.get('offer')).toBe(tip);
  await expect(page.getByText(/tip doesn’t unlock/)).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  onlyPublicRequests(asked);
});

test('discovery shows prices and release profiles, and an unlicensed open returns to the listing', async ({ page }) => {
  const asked = await open(page);
  await page.goto('/artifacts');
  for (const { id, title, line, amount } of profiles) {
    const tile = page.locator('app-catalog-tile').filter({ has: page.getByRole('link', { name: title, exact: true }) });
    await expect(tile).toContainText('$' + (amount / 100).toFixed(2));
    await expect(tile).toContainText(line);
    await expect(tile.getByRole('link')).toHaveAttribute('href', '/u/tide-works/' + id);
  }
  await passesAxe(page);
  for (const id of ['waves', 'song']) {
    await page.goto(`/artifacts/${id}/open`);
    await expect(page).toHaveURL('/u/tide-works/' + id);
    await expect(page.getByTestId('prices')).toBeVisible();
  }
  onlyPublicRequests(asked);
});

test('Saved has what a person bought without saving it, and again among the titles once they save it', async ({ page }) => {
  await signedIn(page);
  await open(page);
  const bought = works.filter(({ id }) => ['waves', 'prints', 'song'].includes(id))
    .map(({ media, purchase: _, tip: __, ...work }) => ({ ...work, coverUrl: media.gallery[0].renditions['preview'].url }));
  const saved: typeof bought = [];
  await page.route('**/api/purchases', (route) => route.fulfill({ json: bought }));
  await page.route('**/api/bookmarks', (route) => route.fulfill({ json: saved }));
  await page.route('**/api/bookmarks/waves', (route) => {
    saved.push(bought[0]);
    return route.fulfill({ status: 204 });
  });
  await page.goto('/saved');
  const names = (within = page.getByRole('main')) => within.locator('app-work-card').getByRole('heading');
  const purchased = page.getByRole('region', { name: 'Purchased' });
  await expect(names(purchased)).toHaveText(['Waves', 'Prints', 'Low tide']);
  await expect(names()).toHaveCount(3);
  for (const item of bought) {
    await expect(purchased.getByRole('link', { name: item.title, exact: true }))
      .toHaveAttribute('href', '/u/tide-works/' + item.id);
  }
  await expect(purchased.getByText('Listen · Music · Ambient')).toBeVisible();
  await expect(page.getByRole('heading', { level: 2 })).toHaveText(['Purchased', 'Saved collections', 'Saved titles']);
  // They are theirs, so nothing says what one costs.
  await expect(page.getByText('$')).toHaveCount(0);
  const receipts = new URL((await page.getByRole('link', { name: 'Receipts and refunds' }).getAttribute('href'))!);
  expect(receipts.origin + receipts.pathname).toBe('https://accounts.example.test/marketplace');
  expect(receipts.searchParams.get('app')).toBe('ayrport');
  expect(receipts.searchParams.has('product')).toBe(false);

  await purchased.getByRole('button', { name: 'Save Waves' }).click();
  await expect(names()).toHaveText(['Waves', 'Prints', 'Low tide', 'Waves']);
  await page.reload();
  await expect(names()).toHaveText(['Waves', 'Prints', 'Low tide', 'Waves']);
  for (const theme of ['light', 'dark']) {
    await page.evaluate((name) => { document.documentElement.dataset['theme'] = name; }, theme);
    await page.waitForFunction(() => document.getAnimations().every(({ playState }) => playState !== 'running'));
    await passesAxe(page);
  }
  await page.setViewportSize({ width: 320, height: 640 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
