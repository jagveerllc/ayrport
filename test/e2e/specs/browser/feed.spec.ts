import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { config, signedIn } from '../../lib/browser-app.ts';

function preview(workId: string, id: string, title: string) {
  return {
    workId, previewId: id, preview: id, mode: 'excerpt', title, workTitle: workId, workSlug: workId, maker: { handle: 'ada' },
    objective: '', seconds: 20, continueAt: null as string | null, cover: null,
    counts: { plays: 0, likes: 3, comments: 0 }, liked: null, discussionEnabled: false,
    completed: false, warmupAllowed: false,
  };
}

const cards = [
  preview('harbor', 'dusk', 'At dusk'),
  { ...preview('swell', 'intro', 'Ocean swell'), purchase: { url: '', offers: [] } },
  { ...preview('tides', 'chapter', 'Low water'), continueAt: 'chapter-two' },
];
const notice = {
  ...preview('wake', 'first', 'The Wake'),
  requiresAcknowledgement: true, content: { audience: 'mature', notes: ['Grief and violence'] },
};

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(violations.map((v) => `${v.id}: ${v.nodes.map((node) => node.target.join(' ')).join(', ')}`)).toEqual([]);
}

async function setup(page: Page, items: ReturnType<typeof preview>[] = cards) {
  const requests: string[] = [];
  const seen = new Set<string>();
  await serveWorks(page, 'https://*.works.example.test', workPage('player.ready();', '<p>Waves</p>'));
  await page.route('**/api/**', (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname;
    requests.push(path + url.search);
    const respond = (json: unknown) => route.fulfill({ json });
    if (path === '/api/config') return respond(config());
    if (path === '/api/settings') return respond({ 'explore.seen': false, 'explore.mature': true });
    if (path === '/api/explore') {
      const hideSeen = url.searchParams.get('hide')?.split(',').includes('seen');
      return respond({ items: items.filter((card) => !hideSeen || !seen.has(card.previewId)), nextCursor: null });
    }
    if (path === '/api/explore/seen' && request.method() === 'DELETE') {
      seen.clear();
      return route.fulfill({ status: 204 });
    }
    if (path.startsWith('/api/explore/seen/') && request.method() === 'PUT') {
      seen.add(path.split('/').at(-1)!);
      return route.fulfill({ status: 204 });
    }
    const match = /^\/api\/works\/([^/]+)\/(previews|launch)$/.exec(path);
    if (!match) return respond([]);
    const [, work, what] = match;
    if (what === 'previews') return respond(items.filter((card) => card.workId === work));
    const { preview: id } = request.postDataJSON();
    expect(request.postDataJSON()).toEqual({ preview: id });
    const card = items.find((item) => item.workId === work && item.preview === id);
    if (!card) return route.fulfill({ status: 404 });
    return respond(launchOf(`https://g-l${id}.works.example.test`, { preview: { id, mode: card.mode, title: card.title, seconds: card.seconds } }));
  });
  return { requests, seen };
}

test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

test('previews lead to the title, to where it is sold, and to the chapter that goes on', async ({ page }) => {
  const { requests } = await setup(page);
  await page.goto('/explore');
  const next = page.getByTestId('explore-next');
  const link = page.getByTestId('full-title');
  const frame = page.getByTestId('preview-frame');
  await expect(frame).toHaveAttribute('title', 'At dusk');
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  await expect(link).toHaveAttribute('href', '/u/ada/harbor/open');
  await expect(page.getByRole('button', { name: 'Report this artifact' })).toBeVisible();
  await next.tap();
  await expect(frame).toHaveAttribute('title', 'Ocean swell');
  await expect(link).toHaveAttribute('href', '/u/ada/swell');
  await expect(page.getByTestId('explore-like')).toHaveCount(0);
  await next.tap();
  await expect(frame).toHaveAttribute('title', 'Low water');
  await expect(link).toHaveText('Continue');
  await expect(link).toHaveAttribute('href', '/u/ada/tides/open?chapter=chapter-two');
  await expect(page).toHaveURL('/explore?work=tides&preview=chapter');
  await page.reload();
  await expect(frame).toHaveAttribute('title', 'Low water');
  expect(requests).toContain('/api/works/tides/previews');
});

test('a visitor picks the order of the feed and lets mature themes in', async ({ page }) => {
  const { requests } = await setup(page);
  await page.goto('/settings/explore');
  const orders = page.getByRole('radiogroup', { name: 'How Explore picks titles' });
  await expect(orders.getByRole('radio')).toHaveCount(3);
  await expect(orders.getByRole('radio', { name: 'Random' })).toBeChecked();
  await orders.getByText('New titles, and those that few people have found.').tap();
  await expect(orders.getByRole('radio', { name: 'Experimental' })).toBeChecked();
  await expect(page.getByRole('switch', { name: 'Mature themes' })).not.toBeChecked();
  await page.getByRole('switch', { name: 'Mature themes' }).tap();
  await expect(page.getByRole('switch', { name: 'What you’ve already seen' })).toHaveCount(0);
  await page.goto('/explore');
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'At dusk');
  expect(requests).toContain('/api/explore?limit=8&sort=experimental&includeMature=true');
});

test('a feed without seen previews ends and starts over on request', async ({ page }) => {
  await signedIn(page);
  const { seen, requests } = await setup(page, cards.slice(0, 2));
  await page.goto('/explore');
  const next = page.getByTestId('explore-next');
  await expect.poll(() => [...seen]).toEqual(['dusk']);
  await next.tap();
  await expect.poll(() => [...seen]).toEqual(['dusk', 'intro']);
  await next.tap();
  await expect(page.getByRole('heading', { name: 'You’ve seen everything' })).toBeVisible();
  await expect(page).toHaveURL('/explore');
  await expect(page.getByRole('link', { name: 'Change what Explore shows' })).toBeVisible();
  await passesAxe(page);
  await page.getByRole('button', { name: 'Start over' }).tap();
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'At dusk');
  expect(requests).toContain('/api/explore/seen');
});

test('skipping the last advisory marks the preview seen without launching it', async ({ page }) => {
  await signedIn(page);
  const { seen, requests } = await setup(page, [notice]);
  await page.goto('/explore');
  await expect(page.getByText('Grief and violence')).toBeVisible();
  expect(seen.size).toBe(0);
  await page.getByRole('button', { name: 'Skip' }).tap();
  await expect(page.getByRole('heading', { name: 'You’ve seen everything' })).toBeVisible();
  expect([...seen]).toEqual(['first']);
  expect(requests.some((url) => url.includes('/launch'))).toBe(false);
});

test('a mature title reveals its previews only after acknowledgement', async ({ page }) => {
  const second = { ...notice, previewId: 'second', preview: 'second' };
  const { requests } = await setup(page, [notice, cards[0], second]);
  await page.route('**/api/works/wake/previews', (route) => route.fulfill({ json: [
    preview('wake', 'first', 'At the river'), preview('wake', 'second', 'The last guest'),
  ] }));
  await page.route('**/api/works/wake/acknowledge', (route) => {
    expect(route.request().postDataJSON()).toEqual({ notes: ['Grief and violence'] });
    return route.fulfill({ status: 204 });
  });
  await page.goto('/explore');
  await expect(page.getByText('Grief and violence')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Before you open' })).toBeVisible();
  await passesAxe(page);
  for (const control of ['preview-frame', 'full-title', 'explore-like', 'explore-share', 'explore-sound', 'explore-pause'])
    await expect(page.getByTestId(control)).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Report this artifact' })).toBeVisible();
  await expect(page).toHaveURL('/explore');
  expect(requests.some((url) => url.includes('/launch'))).toBe(false);

  await page.getByRole('button', { name: 'Skip' }).tap();
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'At dusk');
  await page.getByTestId('explore-prev').tap();
  await page.getByRole('button', { name: 'Show this artifact' }).tap();
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'At the river');
  await expect(page).toHaveURL('/explore?work=wake&preview=first');
  await page.getByTestId('explore-next').tap();
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'At dusk');
  await page.getByTestId('explore-next').tap();
  await expect(page.getByTestId('preview-frame')).toHaveAttribute('title', 'The last guest');
});
