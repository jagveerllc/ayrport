import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

function preview(gameId: string, gameletId: string, title: string, mode: 'view' | 'clip' | 'continue') {
  return {
    kind: 'game', gameId, gameletId, revisionId: 'revision-' + gameletId, mode, slug: gameletId,
    title, gameTitle: gameId, gameSlug: gameId, objective: '', durationSeconds: 20, cover: null,
    counts: { plays: 0, likes: 3, comments: 0 }, liked: null, discussionEnabled: false,
    completed: false, achievementId: null, warmupAllowed: false,
  };
}

const cards = [
  preview('harbor', 'dusk', 'At dusk', 'view'),
  { ...preview('swell', 'intro', 'Ocean swell', 'clip'), purchase: { url: '', offers: [] } },
  { ...preview('tides', 'chapter', 'Low water', 'continue'), routeId: 'chapter-two' },
];
const notice = {
  ...preview('wake', 'first', 'The Wake', 'view'),
  requiresAcknowledgement: true, contentNotes: 'Grief and violence',
};

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(violations.map((v) => `${v.id}: ${v.nodes.map((node) => node.target.join(' ')).join(', ')}`)).toEqual([]);
}

async function setup(page: Page, items: ReturnType<typeof preview>[] = cards) {
  const requests: string[] = [];
  const seen = new Set<string>();
  // The isolated web preview signals readiness without requiring the game SDK.
  await page.route('https://*.example.test/__gamelet*', (route) => route.fulfill({
    contentType: 'text/html',
    body: `<script>
      const params = new URLSearchParams(location.hash.slice(1));
      parent.postMessage({ type: 'ayrport.gamelet.v1', event: 'ready', nonce: params.get('ayrport_nonce'),
        payload: { audio: false } }, params.get('ayrport_origin'));
    </script>`,
  }));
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
      return respond({ items: items.filter((card) => !hideSeen || !seen.has(card.gameletId)), nextCursor: null });
    }
    if (path === '/api/explore/seen' && request.method() === 'DELETE') {
      seen.clear();
      return route.fulfill({ status: 204 });
    }
    if (path.startsWith('/api/explore/seen/') && request.method() === 'PUT') {
      seen.add(path.split('/').at(-1)!);
      return route.fulfill({ status: 204 });
    }
    const match = /^\/api\/games\/([^/]+)\/gamelets(?:\/([^/]+)\/launch)?$/.exec(path);
    if (!match) return respond([]);
    const [, game, slot] = match;
    if (!slot) return respond(items.filter((card) => card.gameId === game));
    const card = items.find((item) => item.gameId === game && item.gameletId === slot);
    if (!card) return route.fulfill({ status: 404 });
    expect(request.postDataJSON()).toEqual({ revisionId: card.revisionId, preview: false });
    const contentOrigin = `https://frame-${slot}.example.test`;
    return respond({
      launchId: 'test-' + slot, entry: 'project', mode: card.mode, slug: card.slug, releaseId: 'release-' + game,
      contentOrigin, embedUrl: contentOrigin + '/__gamelet#ticket=test', bridgeNonce: 'test_nonce_0123456789',
      expiresAt: new Date(Date.now() + 60000).toISOString(), canSave: false,
    });
  });
  return { requests, seen };
}

test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

test('approved previews link to open, purchase and revision-bound continuation pages', async ({ page }) => {
  const { requests } = await setup(page);
  await page.goto('/explore');
  const next = page.getByTestId('explore-next');
  const link = page.getByTestId('full-title');
  const frame = page.getByTestId('gamelet-frame');
  await expect(frame).toHaveAttribute('title', 'At dusk');
  await expect(page.getByTestId('explore-pause')).toBeEnabled();
  await expect(link).toHaveAttribute('href', '/artifacts/harbor/open');
  await expect(page.getByRole('button', { name: 'Report this artifact' })).toBeVisible();
  await next.tap();
  await expect(frame).toHaveAttribute('title', 'Ocean swell');
  await expect(link).toHaveAttribute('href', '/artifacts/swell');
  await expect(page.getByTestId('explore-like')).toHaveCount(0);
  await next.tap();
  await expect(frame).toHaveAttribute('title', 'Low water');
  await expect(link).toHaveText('Continue');
  await expect(link).toHaveAttribute('href', '/artifacts/tides/open?slot=chapter&revision=revision-chapter');
  await expect(page).toHaveURL('/explore?game=tides&gamelet=chapter');
  await page.reload();
  await expect(frame).toHaveAttribute('title', 'Low water');
  expect(requests).toContain('/api/games/tides/gamelets');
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
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'At dusk');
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
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'At dusk');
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
  const second = { ...notice, gameletId: 'second', revisionId: 'revision-second', slug: 'second' };
  const { requests } = await setup(page, [notice, cards[0], second]);
  await page.route('**/api/games/wake/gamelets', (route) => route.fulfill({ json: [
    preview('wake', 'first', 'At the river', 'view'), preview('wake', 'second', 'The last guest', 'view'),
  ] }));
  await page.route('**/api/games/wake/acknowledge', (route) => {
    expect(route.request().postDataJSON()).toEqual({ contentNotes: 'Grief and violence' });
    return route.fulfill({ status: 204 });
  });
  await page.goto('/explore');
  await expect(page.getByText('Grief and violence')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Before you open' })).toBeVisible();
  await passesAxe(page);
  for (const control of ['gamelet-frame', 'full-title', 'explore-like', 'explore-share', 'explore-sound', 'explore-pause'])
    await expect(page.getByTestId(control)).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Report this artifact' })).toBeVisible();
  await expect(page).toHaveURL('/explore');
  expect(requests.some((url) => url.includes('/launch'))).toBe(false);

  await page.getByRole('button', { name: 'Skip' }).tap();
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'At dusk');
  await page.getByTestId('explore-prev').tap();
  await page.getByRole('button', { name: 'Show this artifact' }).tap();
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'At the river');
  await expect(page).toHaveURL('/explore?game=wake&gamelet=first');
  await page.getByTestId('explore-next').tap();
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'At dusk');
  await page.getByTestId('explore-next').tap();
  await expect(page.getByTestId('gamelet-frame')).toHaveAttribute('title', 'The last guest');
});
