import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const card = (kind: string, id: string, title: string, more: object = {}) => ({
  kind, gameId: id, gameletId: null, entry: null, revisionId: 'release', slug: id, title, gameTitle: title, gameSlug: id,
  objective: 'Made for a quiet evening.', durationSeconds: 0, author: 'Mia', cover: null,
  counts: { plays: 0, likes: 3, comments: 0 }, liked: null, discussionEnabled: false, completed: false, ...more,
});
const image = (work: string, id: string, animated = false) => ({
  id, altText: `The ${id}`, previewUrl: `/api/works/${work}/images/${id}/preview`,
  fullUrl: `/api/works/${work}/images/${id}/full`, animated,
});
const cover = (work: string, id: string, animated = false) => ({
  id, kind: 'illustration', altText: `The ${id}`, caption: null, public: true,
  renditions: { full: { url: image(work, id).fullUrl, animated }, preview: { url: image(work, id).previewUrl } },
});
const work = (kind: string, id: string, edition: object, more: object = {}) => ({
  id, kind, title: id, description: '', releaseId: 'release', images: [], ...more,
  edition: { author: 'Mia', language: 'en', direction: 'auto', coverIndex: 0, tags: [], accessibility: [], ...edition },
});

const cards = [
  card('poem', 'tides', 'Low water'),
  card('image', 'harbor', 'Harbor', { cover: cover('harbor', 'dusk') }),
  card('track', 'swell', 'Swell', { cover: cover('swell', 'sea'), durationSeconds: 2 }),
];
const works: Record<string, object> = {
  tides: work('poem', 'tides', { text: 'The sea\n    turns\n\nand turns again.' }),
  harbor: work('image', 'harbor', { coverIndex: 1 }, { images: [image('harbor', 'dawn'), image('harbor', 'dusk')] }),
  swell: work('track', 'swell', {
    waveform: Array.from({ length: 60 }, (_, n) => (n * 37) % 255), durationSeconds: 6, clipStartSeconds: 2, clipDurationSeconds: 2,
  }, { images: [image('swell', 'sea')], audioUrl: '/api/works/swell/audio/all', clipUrl: '/api/works/swell/audio/sample' }),
};

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(violations.map((v) => `${v.id}: ${v.nodes.map((node) => node.target.join(' ')).join(', ')}`)).toEqual([]);
}

/** Silence of this length, as a WAV file. */
function silence(seconds: number): Buffer {
  const data = Buffer.alloc(8000 * seconds, 128);
  const head = Buffer.alloc(44);
  head.write('RIFF', 0);
  head.writeUInt32LE(36 + data.length, 4);
  head.write('WAVEfmt ', 8);
  head.writeUInt32LE(16, 16);
  head.writeUInt16LE(1, 20);
  head.writeUInt16LE(1, 22);
  head.writeUInt32LE(8000, 24);
  head.writeUInt32LE(8000, 28);
  head.writeUInt16LE(1, 32);
  head.writeUInt16LE(8, 34);
  head.write('data', 36);
  head.writeUInt32LE(data.length, 40);
  return Buffer.concat([head, data]);
}

async function setup(page: Page) {
  const requests: string[] = [];
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    const path = url.pathname;
    requests.push(path + url.search);
    const respond = (json: unknown) => route.fulfill({ json });
    if (path === '/api/config') return respond(config({ kinds: ['game', 'poem', 'image', 'track'] }));
    if (path === '/api/explore') {
      const kinds = url.searchParams.get('kinds')?.split(',');
      return respond({ items: cards.filter((c) => !kinds || kinds.includes(c.kind)), nextCursor: null });
    }
    if (path.includes('/images/'))
      return route.fulfill({
        contentType: 'image/svg+xml',
        body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 90 120"><rect width="90" height="120" fill="#276"/></svg>',
      });
    if (path.includes('/audio/')) return route.fulfill({ contentType: 'audio/wav', body: silence(2) });
    const [, id, all] = /^\/api\/works\/(\w+)(\/cards)?$/.exec(path) ?? [];
    if (all) return respond(cards.filter((c) => c.gameId === id));
    if (id in works) return respond(works[id]);
    return respond([]);
  });
  return requests;
}

test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

test('poems, graphics and music take turns in one feed without a selector', async ({ page }) => {
  await setup(page);
  await page.goto('/explore');
  const next = page.getByTestId('explore-next');
  await expect(page.getByTestId('poem-card')).toContainText('and turns again.');
  await expect(page.getByRole('heading', { name: 'Low water' })).toBeVisible();
  await expect(page.getByText('Poem, Mia')).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Explore filters' })).toHaveCount(0);
  // A poem has nothing to pause or to mute.
  await expect(page.getByTestId('explore-pause')).toHaveCount(0);
  await expect(page.getByTestId('explore-sound')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Report this work' })).toBeVisible();

  await next.tap();
  const graphic = page.getByTestId('graphic-card');
  await expect(graphic.getByRole('img', { name: 'The dusk' })).toBeInViewport();
  await expect(page.getByText('1 / 2')).toBeVisible();
  await page.getByRole('button', { name: 'Next graphic' }).tap();
  await expect(page.getByText('2 / 2')).toBeVisible();
  await expect(graphic.getByRole('img', { name: 'The dawn' })).toBeInViewport({ ratio: 0.99 });
  await expect(page.getByRole('button', { name: 'Next graphic' })).toBeDisabled();

  await next.tap();
  await expect(page.getByText('Sample')).toBeVisible();
  await expect(page.getByText('0:02 / 0:02')).toBeVisible();
  // It waits at the end, and goes from the start when asked.
  await page.getByRole('button', { name: 'Replay' }).tap();
  await expect(page.getByRole('button', { name: 'Pause' })).toBeEnabled();
  await page.getByRole('button', { name: 'Pause' }).tap();
  await expect(page.getByTestId('explore-pause')).toHaveAccessibleName('Resume');

  // All of it goes on on its page.
  await page.getByTestId('full-title').tap();
  await expect(page).toHaveURL('/music/swell');
  await expect(page.getByRole('button', { name: 'Pause', exact: true })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL('/explore?work=swell');
  await expect(page.getByText('Sample')).toBeVisible();
});

test('settings leave a type out of the feed', async ({ page }) => {
  const requests = await setup(page);
  await page.goto('/settings/explore');
  for (const name of ['Games', 'Poetry', 'Graphics', 'Music'])
    await expect(page.getByRole('switch', { name })).toBeChecked();
  await page.getByRole('switch', { name: 'Poetry' }).tap();
  await page.goto('/explore');
  await expect(page.getByTestId('graphic-card')).toBeVisible();
  expect(requests).toContain('/api/explore?limit=8&kinds=game,image,track');
  await page.goto('/explore?work=tides');
  await expect(page.getByTestId('poem-card')).toBeVisible();
});

test('a visitor picks the order of the feed and lets mature themes in', async ({ page }) => {
  const requests = await setup(page);
  await page.goto('/settings/explore');
  const orders = page.getByRole('radiogroup', { name: 'How Explore picks titles' });
  await expect(orders.getByRole('radio')).toHaveCount(3);
  await expect(orders.getByRole('radio', { name: 'Random' })).toBeChecked();
  await orders.getByText('New titles, and those that few people have found.').tap();
  await expect(orders.getByRole('radio', { name: 'Experimental' })).toBeChecked();
  await expect(page.getByRole('switch', { name: 'Mature themes' })).not.toBeChecked();
  await page.getByRole('switch', { name: 'Mature themes' }).tap();
  // What needs somebody to go by is there once they sign in.
  await expect(page.getByRole('switch', { name: 'What you’ve already seen' })).toHaveCount(0);
  await page.goto('/explore');
  await expect(page.getByTestId('poem-card')).toBeVisible();
  expect(requests).toContain('/api/explore?limit=8&sort=experimental&includeMature=true');
});

test('a feed without what was seen comes to an end, and starts over on request', async ({ page }) => {
  await signedIn(page);
  await setup(page);
  const seen: string[] = [];
  await page.route('**/api/settings', (route) => route.fulfill({ json: { 'explore.seen': false } }));
  await page.route('**/api/explore?*', (route) => {
    const left = cards.slice(0, 2).filter((c) => !seen.includes(c.gameId));
    return route.fulfill({ json: { items: left, nextCursor: null } });
  });
  await page.route('**/api/explore/seen**', (route) => {
    if (route.request().method() === 'DELETE') seen.length = 0;
    else seen.push(route.request().url().split('/').at(-1)!);
    return route.fulfill({ status: 204 });
  });
  await page.goto('/explore');
  const next = page.getByTestId('explore-next');
  await expect(page.getByTestId('poem-card')).toBeVisible();
  await expect.poll(() => seen).toEqual(['tides']);
  await next.tap();
  await expect(page.getByTestId('graphic-card')).toBeVisible();
  await expect.poll(() => seen).toEqual(['tides', 'harbor']);
  await next.tap();
  await expect(page.getByRole('heading', { name: 'You’ve seen everything' })).toBeVisible();
  await expect(page).toHaveURL('/explore');
  await expect(page.getByRole('link', { name: 'Change what Explore shows' })).toBeVisible();
  await passesAxe(page);
  await page.getByRole('button', { name: 'Start over' }).tap();
  await expect(page.getByTestId('poem-card')).toBeVisible();
});

test('a feed without what was seen asks once about a title, also when it is the only one left', async ({ page }) => {
  await signedIn(page);
  await setup(page);
  const asks = card('story', 'wake', 'The Wake', {
    gameletId: 'first', author: null, objective: '', requiresAcknowledgement: true, contentNotes: 'Grief and violence', warmupAllowed: false,
  });
  const seen: string[] = [];
  await page.route('**/api/settings', (route) => route.fulfill({ json: { 'explore.seen': false, 'explore.mature': true } }));
  await page.route('**/api/explore?*', (route) =>
    route.fulfill({ json: { items: seen.includes('first') ? [] : [asks], nextCursor: null } }));
  await page.route('**/api/explore/seen/*', (route) => {
    seen.push(route.request().url().split('/').at(-1)!);
    return route.fulfill({ status: 204 });
  });
  await page.goto('/explore');
  await expect(page.getByText('Grief and violence')).toBeVisible();
  // The question alone doesn't count as seen.
  await page.waitForTimeout(1500);
  expect(seen).toEqual([]);
  await page.getByRole('button', { name: 'Skip' }).tap();
  await expect(page.getByRole('heading', { name: 'You’ve seen everything' })).toBeVisible();
  expect(seen).toEqual(['first']);
});

test('a card with mature themes says no more than that until the person wants to see it', async ({ page }) => {
  const requests = await setup(page);
  const asks = card('story', 'wake', 'The Wake', {
    gameletId: 'first', author: null, objective: '', requiresAcknowledgement: true, contentNotes: 'Grief and violence', warmupAllowed: false,
  });
  const full = { ...asks, title: 'At the river', objective: 'A boat comes in.', entry: 'excerpt', requiresAcknowledgement: false };
  const second = { ...asks, gameletId: 'second' };
  await page.route('**/api/explore?*', (route) => route.fulfill({ json: { items: [asks, cards[0], second], nextCursor: null } }));
  await page.route('**/api/stories/wake/excerpts', (route) =>
    route.fulfill({ json: [full, { ...full, gameletId: 'second', title: 'The last guest' }] }));
  await page.route('**/api/games/wake/acknowledge', (route) => {
    expect(route.request().postDataJSON()).toEqual({ contentNotes: 'Grief and violence' });
    return route.fulfill({ status: 204 });
  });
  await page.goto('/explore');
  await expect(page.getByText('Grief and violence')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'The Wake' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Before you read' })).toBeVisible();
  await passesAxe(page);
  for (const control of ['explore-like', 'explore-share', 'explore-sound', 'explore-pause'])
    await expect(page.getByTestId(control)).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Report this story' })).toBeVisible();
  // Its address would open with the question alone.
  await expect(page).toHaveURL('/explore');
  expect(requests.some((url) => url.includes('launch'))).toBe(false);

  await page.getByRole('button', { name: 'Skip' }).tap();
  await expect(page.getByTestId('poem-card')).toBeVisible();
  await page.getByTestId('explore-prev').tap();
  await page.getByRole('button', { name: 'Show this story' }).tap();
  await expect(page.getByRole('heading', { name: 'At the river' })).toBeVisible();
  await expect(page.getByTestId('explore-like')).toBeVisible();
  await expect(page).toHaveURL('/explore?story=wake&excerpt=first');
  // The other scene of the same story doesn't ask again.
  await page.getByTestId('explore-next').tap();
  await page.getByTestId('explore-next').tap();
  await expect(page.getByRole('heading', { name: 'The last guest' })).toBeVisible();
});
