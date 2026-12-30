import { expect, test, type Page } from '@playwright/test';
import { config, signedIn, workBy } from '../../lib/browser-app.ts';
import { movingCircle, screenshot } from '../../lib/images.ts';

const id = '16267232-babd-408e-809d-c1869956fac2';
const blueSky = screenshot();
const base = '/api/works/' + id;
const motion = base + '/images/motion';
const still = base + '/images/still';
const graphic = {
  id, title: 'Orbit study', kind: 'image', author: 'Jo', description: 'Motion and stillness.',
  language: 'en', coverUrl: motion + '/preview', alt: 'An orange circle', animated: true, fileCount: 2,
};
const post = {
  ...graphic, releaseId: 'r1', work: workBy(graphic.author), tags: [], contentNotes: '',
  images: [
    { id: 'motion', mediaType: 'image/svg+xml', animated: true, altText: 'An orange circle in motion',
      fullUrl: motion + '/full?releaseId=r1', previewUrl: motion + '/preview?releaseId=r1', caption: 'From side to side.' },
    { id: 'still', mediaType: 'image/webp', animated: false, altText: 'Blue sky',
      fullUrl: still + '/full', previewUrl: still + '/preview', caption: 'At rest.' },
  ],
  edition: { direction: 'auto', allowDownload: true, coverIndex: 0 },
};

async function mockGallery(page: Page) {
  await signedIn(page);
  const requests: URL[] = [];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    requests.push(url);
    const path = url.pathname;
    if (path === '/api/config') return route.fulfill({json: config({kinds: ['poem', 'image']})});
    if (path === '/api/works') return route.fulfill({json: {items: [graphic], nextCursor: null}});
    if (path === base) return route.fulfill({json: post});
    if (path === motion + '/full') return route.fulfill({contentType: 'image/svg+xml', body: movingCircle});
    if (path.startsWith(base + '/images/')) return route.fulfill({contentType: 'image/png', body: blueSky});
    return route.fulfill({json: []});
  });
  return requests;
}

test('Graphics lists animated sets and opens old links with their original parameters', async ({ page }) => {
  const requests = await mockGallery(page);
  await page.goto('/images?q=orbit#results');
  await expect(page).toHaveURL('/graphics?q=orbit#results');
  await expect(page.getByRole('link', { name: /Orbit study/ })).toHaveAttribute('href', '/graphics/' + id);
  expect(requests.find(url => url.pathname === '/api/works')?.searchParams.get('kind')).toBe('image');
  expect(requests.some(url => url.pathname === motion + '/full')).toBe(false);
  await page.goto('/images/' + id + '?preview=true&releaseId=r1');
  await expect(page).toHaveURL('/graphics/' + id + '?preview=true&releaseId=r1');
  const gallery = page.getByRole('region', { name: 'Gallery' });
  await expect(gallery.getByRole('img', { name: 'An orange circle in motion' })).toHaveJSProperty('naturalWidth', 400);
  expect(requests.find(url => url.pathname === base)?.search).toBe('?preview=true&releaseId=r1');
  await expect(gallery.locator('svg:not(button svg), object, iframe, embed')).toHaveCount(0);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await expect(gallery.getByRole('img', { name: 'An orange circle in motion' })).toHaveJSProperty('naturalWidth', 640);
});

test('a phone gallery starts still with reduced motion, supports playback, navigation and SVG downloads', async ({ page }) => {
  const requests = await mockGallery(page);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/graphics/' + id);
  const gallery = page.getByRole('region', { name: 'Gallery' });
  const image = gallery.getByRole('img', { name: 'An orange circle in motion' });
  await expect(gallery).toBeVisible({timeout: 25_000});
  await expect(image).toHaveJSProperty('naturalWidth', 640);
  expect(requests.some(url => url.pathname === motion + '/full')).toBe(false);
  await gallery.getByRole('button', { name: 'Play animation' }).click();
  await expect(image).toHaveJSProperty('naturalWidth', 400);
  await expect(image).toHaveAttribute('src', /^blob:/);
  await gallery.getByRole('button', { name: 'Pause animation' }).click();
  await expect(image).toHaveJSProperty('naturalWidth', 640);
  const download = page.waitForEvent('download');
  await gallery.getByRole('button', { name: 'Download' }).click();
  expect((await download).suggestedFilename()).toBe('Orbit study-1.svg');
  const downloaded = requests.find(url => url.searchParams.has('download'));
  expect(downloaded?.pathname).toBe(motion + '/full');
  expect(downloaded?.searchParams.get('releaseId')).toBe('r1');
  await gallery.getByRole('button', { name: 'Zoom' }).click();
  await gallery.press('ArrowRight');
  await expect(gallery.getByText('1 / 2')).toBeVisible();
  await gallery.getByRole('button', { name: 'Fit' }).click();
  await gallery.press('ArrowRight');
  await expect(page.getByText('At rest.')).toBeVisible();
  await expect(page.getByRole('button', { name: /Show graphic 2/ })).toHaveAttribute('aria-current', 'true');
  await expect(gallery.getByRole('button', { name: /animation/ })).toHaveCount(0);
  await page.getByRole('button', { name: /Show graphic 1/ }).click();
  await expect(page.getByText('From side to side.')).toBeVisible();
  await expect(gallery.getByRole('button', { name: 'Play animation' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('a publisher adds several files at once, describes each, then chooses the cover and order', async ({ page }) => {
  await signedIn(page);
  await page.setViewportSize({ width: 390, height: 844 });
  const path = '/api/workspaces/team/games/' + id;
  const draft = { ...graphic, work: workBy('Jo'), tags: [], contentNotes: '', workspaceId: 'team', slug: 'orbit', supportUrl: '', audience: 'Private',
    isPublished: false, isHidden: false, hasValidatedRelease: false, activeReleaseId: null,
    metadataRevision: 1, liveMetadataRevision: 1, stateToken: 'v1' };
  const files = post.images.map(art => ({
    id: art.id, kind: 'illustration', status: 'Ready', altText: '', caption: null as string | null,
    image: { renditions: {
      preview: { url: path + '/media/' + art.id + '/preview' },
      full: { url: path + '/media/' + art.id + '/full', mediaType: art.mediaType, animated: art.animated },
    }},
  }));
  const uploads: string[] = [];
  let kept: unknown;
  const editions: unknown[] = [];
  await page.route('**/api/**', async route => {
    const req = route.request();
    const url = new URL(req.url()).pathname;
    if (url === '/api/config') return route.fulfill({json: config({kinds: ['image']})});
    if (url === '/api/workspaces') return route.fulfill({json: [
      { id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true },
    ]});
    if (url === '/api/workspaces/team/games') return route.fulfill({json: { items: [draft], nextCursor: null, total: 1 }});
    if (url === '/api/workspaces/team/usage') return route.fulfill({json: {
      games: 1, publishedGames: 0, retainedBytes: 10, deliveredBytesThisMonth: 0, limits: {},
    }});
    if (url === path) return route.fulfill({json: draft});
    if (url === path + '/media' && req.method() === 'POST') {
      uploads.push(req.postDataBuffer()?.toString() ?? '');
      return route.fulfill({status: 202, json: {id: files[uploads.length - 1].id, status: 'Pending'}});
    }
    if (url === path + '/media') return route.fulfill({json: {items: files.slice(0, uploads.length)}});
    if (url.endsWith('/preview')) return route.fulfill({contentType: 'image/png', body: blueSky});
    const item = files.find(file => url === path + '/media/' + file.id);
    if (item && req.method() === 'PATCH') Object.assign(item, req.postDataJSON());
    if (item) return route.fulfill({json: item});
    if (url === path + '/draft') {
      if (req.method() !== 'PUT') return route.fulfill({status: 204, headers: { 'X-Ayrport-Release-Revision': '0' }});
      kept = req.postDataJSON().content;
      return route.fulfill({json: { revision: 'd1', updatedAt: '2026-12-30T10:00:00Z' }});
    }
    if (url === path + '/editions') {
      expect(req.headers()['if-ayrport-release-revision']).toBe('0');
      expect(req.headers()['if-ayrport-draft-revision']).toBe('d1');
      editions.push(req.postDataJSON());
      return route.fulfill({json: { releaseId: 'r1' }});
    }
    if (url === path + '/releases' && editions.length) return route.fulfill({json: [
      { id: 'r1', createdAt: '2026-11-19T10:00:00Z' },
    ]});
    return route.fulfill({json: []});
  });
  await page.goto('/w/arcade');
  await expect(page.getByRole('heading', { name: 'Create', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Blank graphic', pressed: true })).toBeVisible();
  await page.getByRole('link', { name: /Manage graphic/ }).click();
  await page.getByLabel('Add graphics').setInputFiles([
    { name: 'moving.svg', mimeType: 'image/svg+xml', buffer: movingCircle },
    { name: 'blue.png', mimeType: 'image/png', buffer: blueSky },
  ]);
  // Each file goes up as soon as it is chosen, and only then asks what it shows.
  for (const [i, art] of post.images.entries()) {
    const fields = page.getByRole('article', { name: 'Graphic ' + (i + 1) });
    await expect(fields.locator('img')).toBeVisible({ timeout: 25_000 });
    await fields.getByLabel('What it shows').fill(art.altText);
    await fields.getByLabel('Caption').fill(art.caption);
  }
  expect(uploads).toHaveLength(2);
  await expect(page.getByText('Animated SVG', { exact: true })).toBeVisible();
  await page.getByRole('article', { name: 'Graphic 2' }).getByRole('button', { name: 'Set as cover' }).click();
  await page.getByRole('article', { name: 'Graphic 2' }).getByRole('button', { name: 'Earlier' }).click();
  await expect.poll(() => JSON.stringify(kept)).toContain('An orange circle in motion');
  await page.getByRole('button', { name: 'Save version', exact: true }).click();
  await expect(page.getByRole('link', { name: 'Open private preview' }))
    .toHaveAttribute('href', '/graphics/' + id + '?preview=true&releaseId=r1');
  expect(editions).toMatchObject([{ mediaIds: ['still', 'motion'], coverIndex: 0 }]);
  expect(files.map(({ altText, caption }) => ({ altText, caption })))
    .toEqual(post.images.map(({ altText, caption }) => ({ altText, caption })));
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});
