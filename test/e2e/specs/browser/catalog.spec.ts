import { expect, test } from '@playwright/test';
import { config, goBack, signedIn } from '../../lib/browser-app.ts';
import { screenshot } from '../../lib/images.ts';

function card(id: string) {
  return { id, slug: id, title: 'Orbit ' + id, description: 'Explore the stars.' };
}

const teams = ['east', 'west'].map((slug) => ({
  id: slug, slug, name: 'Arcade ' + slug, kind: 'Team', role: 'Owner', canPublish: true,
}));

test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

test.beforeEach(async ({ page }) => {
  await signedIn(page);
  await page.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path.endsWith('/usage')) return route.fulfill({
      json: { works: 0, publishedWorks: 0, retainedBytes: 0, deliveredBytesThisMonth: 0, limits: {} },
    });
    if (path === '/api/explore') return route.fulfill({ json: { items: [], nextCursor: null } });
    if (path === '/api/workspaces') return route.fulfill({ json: teams });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    if (path.startsWith('/api/works/') && !path.endsWith('/scores')) return route.fulfill({ json: card(path.split('/')[3]) });
    if (path === '/api/works' || path.endsWith('/team-works')) return route.fulfill({ json: { items: [], nextCursor: null } });
    return route.fulfill({ json: [] });
  });
});

test('Back and Forward show the list as it was left, without loading it again', async ({ page }) => {
  await page.route('**/api/works?*', async (route) => {
    const second = new URL(route.request().url()).searchParams.get('cursor') === 'second';
    const items = Array.from({ length: second ? 4 : 24 }, (_, i) => card(String(i + (second ? 24 : 0))));
    await route.fulfill({ json: { items, nextCursor: second ? null : 'second' } });
  });
  await page.route('**/team-works*', (route) => route.fulfill({
    json: { items: Array.from({ length: 8 }, (_, i) => card('east-' + i)), nextCursor: null },
  }));
  await page.goto('/artifacts?q=orbit&touch=true');
  await page.getByRole('button', { name: 'Show all from this team' }).tap();
  await page.getByRole('button', { name: 'Load more artifacts' }).tap();
  const item = page.getByRole('link', { name: 'Orbit 25', exact: true });
  await item.evaluate((element) => element.scrollIntoView({ block: 'center' }));
  const top = () => item.evaluate((element) => element.getBoundingClientRect().top);
  const y = await top();
  await item.tap();
  await expect(page).toHaveTitle('Orbit 25 · Ayrport');
  // The bar has the title's color, and gives it back.
  await expect(page.locator('html')).toHaveAttribute('data-title');

  const requests: string[] = [];
  page.on('request', (request) => {
    if (/api\/works\?|team-works/.test(request.url())) requests.push(request.url());
  });
  const seen = await goBack(page, () => ({
    title: document.title,
    top: [...document.querySelectorAll('a[href="/artifacts/25"]')].find((link) => link.textContent!.trim() === 'Orbit 25')
      ?.getBoundingClientRect().top,
    team: document.querySelectorAll('[data-testid="team-works"] app-work-tile').length,
  }));
  await expect(page.locator('html')).not.toHaveAttribute('data-title');
  expect(seen.slice(1)).toEqual(Array(seen.length - 1).fill({ title: 'Discover · Ayrport', top: y, team: 8 }));
  await expect(item).toBeFocused();
  await page.goForward();
  await expect(page.getByRole('heading', { level: 1, name: 'Orbit 25' })).toBeVisible();
  await expect(page.locator('html')).toHaveAttribute('data-title');
  await expect(page).toHaveTitle('Orbit 25 · Ayrport');
  await page.goBack();
  await expect(item).toBeFocused();
  expect(await top()).toBe(y);
  await expect(page.getByRole('searchbox')).toHaveValue('orbit');
  await expect(page.getByLabel('Device')).toHaveValue('touch');
  expect(requests).toEqual([]);
});

test('a list from before a workspace change never comes back, nor does its query', async ({ page }) => {
  const westSearches: (string | null)[] = [];
  await page.route('**/team-works*', async (route) => {
    const url = new URL(route.request().url());
    const team = url.pathname.includes('/west/') ? 'west' : 'east';
    if (team === 'west') westSearches.push(url.searchParams.get('q'));
    return route.fulfill({ json: { items: [card(team + '-1')], nextCursor: null } });
  });
  await page.goto('/artifacts?q=east');
  await page.getByRole('link', { name: /Orbit east-1/ }).tap();
  await expect(page.getByRole('heading', { level: 1, name: 'Orbit east-1' })).toBeVisible();
  await page.goBack();
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Studio' }).tap();
  await page.getByTestId('workspace-switcher').tap();
  await page.getByTestId('switch-west').tap();
  await expect(page).toHaveURL(/\/w\/west$/);
  await page.evaluate(() => history.go(-2)); // Past the studio of the first team, which would choose that one again.
  await expect(page.getByRole('searchbox')).toHaveValue('');
  await expect(page).toHaveURL('/artifacts');
  await expect(page.getByTestId('team-works')).toContainText('Shared with Arcade west');
  await expect.poll(() => westSearches).toContain(null);
  expect(westSearches.every((search) => search === null)).toBe(true);
});

test('failed private images retry with the same access path and Escape returns focus at 320px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  const rendition = (size: string) => ({ url: '/api/works/one/media/shot/' + size + '?preview=true', width: 640, height: 360 });
  const image = {
    id: 'shot', public: false, kind: 'screenshot', altText: 'A blue planet',
    renditions: { thumb: rendition('thumb'), preview: rendition('preview'), full: rendition('full') },
  };
  const art = { url: '/api/works/one/media/cover/full?preview=true', width: 640, height: 640 };
  const cover = { ...image, id: 'cover', kind: 'cover', altText: '', renditions: { thumb: art, preview: art, full: art } };
  await page.route('**/api/works/one/media/cover/*', (route) => route.fulfill({ contentType: 'image/png', body: screenshot() }));
  const attempts: Record<string, number> = {};
  await page.route('**/api/works/one?preview=true', (route) => route.fulfill({ json: { ...card('one'), media: { gallery: [cover, image] } } }));
  await page.route('**/api/works/one/media/shot/*?preview=true', (route) => {
    const size = new URL(route.request().url()).pathname.split('/').at(-1)!;
    attempts[size] = (attempts[size] ?? 0) + 1;
    if (size !== 'thumb' && attempts[size] === 1) return route.fulfill({ status: 404 });
    return route.fulfill({ contentType: 'image/png', body: screenshot() });
  });
  await page.goto('/artifacts/one?preview=true&release=selected');
  await expect(page.getByRole('link', { name: 'Open private preview' })).toHaveAttribute('href', '/artifacts/one/open?preview=true&release=selected');
  const stage = page.getByRole('button', { name: /Enlarge image/ });
  await stage.tap();
  const viewer = page.getByRole('dialog');
  await viewer.getByRole('button', { name: 'Retry' }).tap();
  await expect(viewer.getByRole('img')).toHaveAttribute('src', /^blob:/);
  await expect.poll(() => viewer.locator('img').evaluate((img) => (img as HTMLImageElement).naturalWidth)).toBe(640);
  await viewer.getByRole('button', { name: 'Zoom in' }).tap();
  await viewer.getByRole('button', { name: 'Fit' }).tap();
  await page.keyboard.press('Escape');
  await expect(viewer).toBeHidden();
  await expect(stage).toBeFocused();
  expect(attempts.full).toBe(2);
});

test('a long word in the name of a title stays whole on a phone', async ({ page }) => {
  await page.route('**/api/works/one', (route) => route.fulfill({ json: { ...card('one'), title: 'Counterclockwise' } }));
  await page.goto('/artifacts/one');
  const heading = page.getByRole('heading', { name: 'Counterclockwise', level: 1 });
  const lines = () => heading.evaluate(({ firstChild }) => {
    const range = document.createRange();
    range.selectNodeContents(firstChild!);
    return range.getClientRects().length;
  });
  await expect(heading).toBeVisible();
  await expect.poll(lines).toBe(1);
  await page.setViewportSize({ width: 320, height: 700 });
  await expect.poll(lines).toBe(1);
});

test('a search says that there is something in the list, and fits a small phone', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await page.route('**/api/works?*', (route) => route.fulfill({ json: { items: [card('one'), card('two')], nextCursor: null } }));
  await page.goto('/artifacts');
  const search = page.getByRole('searchbox', { name: 'Search artifacts' });
  await expect(page.getByRole('button', { name: 'Following' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
  expect((await search.boundingBox())!.width).toBeGreaterThan(250);
  await search.fill('orbit');
  await expect(page.locator('[aria-live="polite"]', { hasText: '2 artifacts shown' })).toBeAttached();
  await page.goto('/me/data');
  await expect(page.getByRole('button', { name: 'Take my name back everywhere' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
});
