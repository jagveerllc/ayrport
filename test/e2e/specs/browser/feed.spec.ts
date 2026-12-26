import { expect, test, type Page } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';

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
