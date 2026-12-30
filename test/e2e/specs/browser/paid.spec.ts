// A title that has to be bought says what it is and what it costs, everywhere. Only the title itself stays closed.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config, signedIn, workBy } from '../../lib/browser-app.ts';

const kinds = ['game', 'story', 'poem', 'image', 'track'];
const marketplace = 'https://accounts.example.test/marketplace?product=ayrport&resource=';
const offer = (label: string, amount: number, kind = 'sale') => ({ label, kind, amount, currency: 'usd' });
const sale = 'listing-' + 'c'.repeat(32);
const tip = 'listing-' + 'd'.repeat(32);
const maker = { id: 'ws_1', kind: 'team', handle: 'tide-works', displayName: 'Tide Works' };
const details = {
  description: 'Sail a paper boat through a harbour that remembers every wave.', color: '#0b3d5c', maker, tags: [], likes: 12,
};
const picture = {
  id: 'cover', kind: 'cover', altText: 'A paper boat', public: true,
  renditions: Object.fromEntries(['full', 'w640', 'w1280', 'preview'].map((name) =>
    [name, { url: `/api/games/waves/media/cover/${name}`, width: 640, height: 360 }])),
};
const edition = { direction: 'auto', allowDownload: false, coverIndex: 0 };
const made = { ...details, tags: ['sea'], contentNotes: '', work: workBy('Ada') };
const cover = { id: 'c1', altText: 'A lighthouse', previewUrl: '/api/works/prints/images/c1/preview', fullUrl: '/api/works/prints/images/c1/preview' };

const games = [{
  ...details, id: 'waves', slug: 'waves', kind: 'game', title: 'Waves', controls: 'Steer with the arrow keys.',
  media: { gallery: [picture] },
  purchase: { url: marketplace + 'waves', offers: [offer('Waves', 500), offer('Every game of ours', 200, 'monthly')] },
}];
const stories = [{
  ...details, id: 'harbour', slug: 'harbour', kind: 'story', title: 'Harbour', media: { gallery: [picture] },
  work: workBy('Ada', { minutes: 6, narrated: true }),
  purchase: { url: marketplace + 'harbour', offers: [offer('Harbour', 300)] },
}];
const works = [
  { ...made, id: 'tides', kind: 'poem', title: 'Tides', images: [], edition: { ...edition, excerpt: 'The sea\n  turns' },
    purchase: { url: marketplace + 'tides&offer=' + sale, offers: [offer('Tides', 100)] },
    tip: { url: marketplace + 'tides&offer=' + tip, offers: [offer('Tides', 200, 'tip')] } },
  { ...made, id: 'prints', kind: 'image', title: 'Prints', images: [cover], fileCount: 6, edition,
    purchase: { url: marketplace + 'prints', offers: [offer('Prints', 900)] } },
  { ...made, id: 'song', kind: 'track', title: 'Low tide', images: [], clipUrl: '/api/works/song/audio/clip',
    edition: { ...edition, durationSeconds: 185, clipDurationSeconds: 30 },
    purchase: { url: marketplace + 'song', offers: [offer('Low tide', 150)] } },
];

/** What the page asked for, without the lists of titles. */
async function open(page: Page): Promise<string[]> {
  const asked: string[] = [];
  await page.route('**/api/**', (route) => {
    const { pathname } = new URL(route.request().url());
    asked.push(`${route.request().method()} ${pathname}`);
    if (pathname === '/api/config') return route.fulfill({ json: config({ kinds, storyExcerpts: true }) });
    if (pathname === '/api/games/waves/gamelets' || pathname === '/api/stories/harbour/excerpts')
      return route.fulfill({ json: [{ gameletId: 'free', title: 'Try the harbour', durationSeconds: 20 }] });
    if (/\/(media|images)\//.test(pathname))
      return route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 9"><path fill="#f2b705" d="M0 0h16v9H0z"/><path fill="#fff" d="m3 6 5-4 5 4z"/></svg>' });
    if (pathname === '/api/games') return route.fulfill({ json: { items: games, nextCursor: null } });
    if (pathname === '/api/stories') return route.fulfill({ json: { items: stories, nextCursor: null } });
    if (pathname === '/api/works') return route.fulfill({ json: { nextCursor: null, items: [
      ...games.map(({ media: _, ...game }) => ({ ...game, coverUrl: picture.renditions['w640'].url })),
      ...works.map(({ images, edition, work, ...title }) =>
        ({ ...title, author: work.author, excerpt: 'excerpt' in edition ? edition.excerpt : null, coverUrl: images[0]?.previewUrl })),
    ] } });
    const title = [...games, ...stories, ...works].find(({ id }) => pathname.endsWith('/' + id));
    if (title) return route.fulfill({ json: title });
    if (/\/(comments|jams)$/.test(pathname)) return route.fulfill({ json: { items: [], nextCursor: null } });
    if (pathname === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-22', challenge: null } });
    return route.fulfill({ json: [] });
  });
  return asked;
}

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(violations.filter(({ impact }) => impact === 'serious' || impact === 'critical')).toEqual([]);
}

const pages = [
  { path: '/games/waves', prices: ['Waves $5.00 plus tax', 'Every game of ours $2.00 per month plus tax'], shows: 'Steer with the arrow keys.' },
  { path: '/stories/harbour', prices: ['$3.00 plus tax'], shows: 'Language' },
  { path: '/poetry/tides', prices: ['$1.00 plus tax'], shows: 'The whole poem opens once you buy it.' },
  { path: '/graphics/prints', prices: ['$9.00 plus tax'], shows: '6 files' },
  { path: '/music/song', prices: ['$1.50 plus tax'], shows: '0:30' },
];

for (const { path, prices, shows } of pages) {
  test(`${path} shows a guest what it costs, and a signed-in person where to buy it`, async ({ page, browser }) => {
    const asked = await open(page);
    await page.goto(path);
    await expect(page.getByTestId('prices').getByRole('listitem')).toHaveText(prices);
    await expect(page.getByText(shows).first()).toBeVisible();
    await expect(page.getByText(details.description).first()).toBeAttached();
    await expect(page.getByRole('button', { name: 'Sign in to buy' })).toBeVisible();
    for (const opener of ['play', 'read', 'like', 'game-like', 'story-like'])
      await expect(page.getByTestId(opener)).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Full screen' })).toHaveCount(0);
    await passesAxe(page);
    // Only free samples may be requested before a license is confirmed.
    expect(asked.filter((url) => /\/(comments|scores|achievements|cards|audio|launch)\b/.test(url))).toEqual([]);
    if (path.startsWith('/games/') || path.startsWith('/stories/'))
      await expect(page.getByRole('link', { name: /Try the harbour/ })).toHaveAttribute('href', /\/explore\?.*=free/);

    const context = await browser.newContext({ viewport: { width: 320, height: 640 } });
    const phone = await context.newPage();
    await signedIn(phone);
    await open(phone);
    await phone.goto(path);
    const buy = phone.getByRole('link', { name: 'Buy', exact: true });
    await expect(buy).toBeVisible();
    const link = new URL((await buy.getAttribute('href'))!);
    expect(link.origin + link.pathname).toBe('https://accounts.example.test/marketplace');
    expect(link.searchParams.get('resource')).toBe(path.split('/')[2]);
    expect(link.searchParams.get('return')).toContain(path);
    expect(await phone.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await passesAxe(phone);
    await context.close();
  });
}

test('a paid poem separates the license from the optional tip and keeps the passage free', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await signedIn(page);
  await open(page);
  await page.goto('/poetry/tides');
  await expect(page.locator('#poem')).toContainText('The sea');
  await expect(page.getByText(/personal, nontransferable license/)).toBeVisible();
  const link = (name: string) => page.getByRole('link', { name, exact: true }).getAttribute('href');
  expect(new URL((await link('Buy'))!).searchParams.get('offer')).toBe(sale);
  expect(new URL((await link('Tip the creator $2.00'))!).searchParams.get('offer')).toBe(tip);
  await expect(page.getByText(/tip doesn’t unlock/)).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('a paid gallery loads exactly its free cover', async ({ page }) => {
  const asked = await open(page);
  await page.goto('/graphics/prints');
  await expect(page.getByRole('img', { name: cover.altText }).first()).toBeVisible();
  await expect(page.locator('app-work-tile').filter({ hasText: 'Tides' })).toBeVisible();
  expect(asked.filter(url => url.includes('/images/'))).toEqual(['GET ' + cover.fullUrl]);
  await expect(page.getByRole('button', { name: 'Next graphic' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Download' })).toHaveCount(0);
});

test('a paid gallery allows downloading only the public cover when the creator enables it', async ({ page }) => {
  const asked = await open(page);
  const full = '/api/works/prints/images/c1/full';
  await page.route('**/api/works/prints', route => route.fulfill({ json: {
    ...works[1], images: [{ ...cover, fullUrl: full + '?releaseId=release' }],
    edition: { ...edition, allowDownload: true },
  } }));
  await page.goto('/graphics/prints');
  await expect(page.getByRole('img', { name: cover.altText }).first()).toBeVisible();
  const downloaded = page.waitForEvent('download');
  const request = page.waitForRequest('**/images/c1/full?releaseId=release&download=true');
  await page.getByRole('button', { name: 'Download' }).click();
  await request;
  expect((await downloaded).suggestedFilename()).toBe('Prints-1.webp');
  expect(asked.filter(url => url.includes('/images/'))).toEqual(['GET ' + full, 'GET ' + full]);
  await expect(page.getByRole('button', { name: 'Next graphic' })).toHaveCount(0);
});

test('lists say what each title costs, and an address that opens one leads to its page', async ({ page }) => {
  const asked = await open(page);
  await page.goto('/games');
  await expect(page.locator('app-game-tile').filter({ hasText: 'Waves' })).toContainText('$5.00');
  await page.goto('/works');
  for (const price of ['$5.00', '$1.00', '$9.00', '$1.50'])
    await expect(page.getByText(price, { exact: true })).toBeVisible();
  await passesAxe(page);
  await page.goto('/games/waves/play');
  await expect(page).toHaveURL('/games/waves');
  await page.goto('/stories/harbour/read');
  await expect(page).toHaveURL('/stories/harbour');
  await expect(page.getByTestId('prices')).toBeVisible();
  expect(asked.some((url) => url.endsWith('/launch'))).toBe(false);
});

test('the sample of a track plays in place of the track', async ({ page }) => {
  const asked = await open(page);
  const sample = page.waitForRequest('**/api/works/song/audio/clip**');
  await page.goto('/music/song');
  await page.getByTestId('listen').click();
  await sample;
  expect(asked.filter(url => url.includes('/audio/')).every(url => url.endsWith('/clip'))).toBe(true);
});

test('Saved has what a person bought without saving it, and again among the titles once they save it', async ({ page }) => {
  await signedIn(page);
  await open(page);
  const bought = [...games.map(({ media: _, purchase: __, ...game }) => ({ ...game, coverUrl: picture.renditions['w640'].url })),
    ...works.slice(1).map(({ images, edition: _, work, purchase: __, ...title }) => ({ ...title, author: work.author, coverUrl: images[0]?.previewUrl }))];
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
