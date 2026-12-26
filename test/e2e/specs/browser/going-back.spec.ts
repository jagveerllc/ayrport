import { expect, test, type Page } from '@playwright/test';
import { config, goBack, signedIn } from '../../lib/browser-app.ts';

const origin = 'https://story.example.test';
const story = {
  id: 'book', slug: 'book', kind: 'story', title: 'Crossings', description: 'Six letters.',
  story: { author: 'Ada', language: 'en', minutes: 9, narrated: true, accessibility: [] },
};
const launch = {
  embedUrl: origin + '/index.html#ticket=example', contentOrigin: origin, bridgeNonce: 'nonce_0123456789abc', canSave: true,
};
const autosave = '**/api/games/book/saves/autosave';

/** A story that keeps the place when it is paused, as the packaged reader does. */
const reader = `<h1>The sea</h1><script>
  const params = new URLSearchParams(location.hash.slice(1));
  const send = (body) => parent.postMessage({
    protocol: 'ayrport.bridge', version: 2, nonce: params.get('ayrport_nonce'), ...body,
  }, params.get('ayrport_origin'));
  const save = (chapter) => send({ type: 'request', id: chapter, method: 'save', payload: {
    slot: 'autosave', expectedRevision: null, data: { chapter },
  } });
  addEventListener('message', ({ data }) => { if (data.data?.type === 'pause') save('two'); });
  save('one');
  send({ type: 'lifecycle', event: 'ready' });
</script>`;

async function setup(page: Page) {
  const saves: string[] = [];
  const requests: string[] = [];
  let saved: object | null = null;
  let release = () => {};
  const held = new Promise<void>((resolve) => { release = resolve; });
  await signedIn(page);
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    requests.push(path);
    if (path === '/api/config') return route.fulfill({ json: config({ kinds: ['game', 'story'] }) });
    if (path === '/api/stories/book') return route.fulfill({ json: story });
    if (path === '/api/stories/book/launch') return route.fulfill({ json: launch });
    if (path === '/api/stories' || path === '/api/games') return route.fulfill({ json: { items: [story], nextCursor: null } });
    return route.fulfill({ json: [] });
  });
  await page.route(autosave, async (route) => {
    if (route.request().method() !== 'PUT')
      return saved ? route.fulfill({ json: saved, headers: { ETag: '"1"' } })
        : route.fulfill({ status: 404, json: { code: 'save-not-found' } });
    const { chapter } = route.request().postDataJSON().data;
    if (chapter === 'two') await held;
    saves.push(chapter);
    saved = { slot: 'autosave', data: { chapter }, revision: '"1"', updatedAt: '2026-12-20T10:00:00Z' };
    return route.fulfill({ json: saved });
  });
  await page.route(origin + '/**', (route) => route.fulfill({ contentType: 'text/html', body: reader }));
  return { saves, requests, release };
}

test('leaving a story shows its page at once, and its last bookmark still arrives', async ({ page }) => {
  const { saves, requests, release } = await setup(page);
  await page.goto('/stories');
  await page.getByRole('link', { name: 'Crossings' }).first().click();
  await page.getByRole('button', { name: 'Read', exact: true }).click();
  await expect(page.getByTestId('story-frame')).toBeVisible();
  await expect.poll(() => saves).toEqual(['one']);

  // The first frame may still belong to the story. After it there is only its page, however long the save takes.
  const seen = await goBack(page, () => ({
    heading: document.querySelector('app-story-detail h1')?.textContent?.trim(),
    reader: getComputedStyle(document.querySelector('app-story-reader')!).opacity,
    title: document.title,
  }));
  expect(seen.slice(1)).toEqual(Array(seen.length - 1).fill({ heading: 'Crossings', reader: '0', title: 'Crossings · Ayrport' }));
  release();
  await expect(page.locator('app-story-reader')).toHaveCount(0);
  expect(saves).toEqual(['one', 'two']);
  await expect(page.getByRole('button', { name: 'Resume' })).toBeVisible();
  expect(requests.filter((path) => path === '/api/stories/book')).toHaveLength(2);
});

test('the link out of a story goes back, so that Back doesn’t open the story again', async ({ page }) => {
  const { release } = await setup(page);
  release();
  await page.goto('/stories');
  await page.getByRole('link', { name: 'Crossings' }).first().click();
  await page.getByRole('button', { name: 'Watch' }).click();
  await expect(page.getByTestId('story-frame')).toBeVisible();
  await page.getByRole('link', { name: 'Exit to story details' }).click();
  await expect(page).toHaveURL('/stories/book');
  await page.goBack();
  await expect(page).toHaveURL('/stories');
  // From an address of its own there is nothing to go back to: the story's page takes its place.
  await page.goto('/stories/book/read');
  await page.getByRole('link', { name: 'Exit to story details' }).click();
  await expect(page.getByRole('heading', { name: 'Crossings' })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL('/stories');
});

test('a story that could not save its place asks before it is left', async ({ page }) => {
  await setup(page);
  await page.route(autosave, (route) => route.request().method() === 'PUT'
    ? route.fulfill({ status: 503, json: {} }) : route.fallback());
  await page.goto('/stories/book');
  await page.getByRole('button', { name: 'Watch' }).click();
  await expect(page.getByText('Not saved')).toBeVisible();
  await page.getByRole('link', { name: 'Exit to story details' }).click();
  const question = page.getByRole('alertdialog');
  await question.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL('/stories/book/read');
  await page.getByRole('link', { name: 'Exit to story details' }).click();
  await question.getByRole('button', { name: 'Leave' }).click();
  await expect(page).toHaveURL('/stories/book');
});

test('a last bookmark that is lost after leaving is said on the next page', async ({ page }) => {
  const { saves } = await setup(page);
  await page.route(autosave, (route) => route.request().postDataJSON()?.data.chapter === 'two'
    ? route.fulfill({ status: 503, json: {} }) : route.fallback());
  await page.goto('/stories/book');
  await page.getByRole('button', { name: 'Watch' }).click();
  await expect.poll(() => saves).toEqual(['one']);
  await page.getByRole('link', { name: 'Exit to story details' }).click();
  await expect(page.getByRole('heading', { name: 'Crossings' })).toBeVisible();
  await expect(page.getByText('Your latest progress in Crossings may not be saved.')).toBeVisible();
});

test('one game after another, each page is there again on the way back', async ({ page }) => {
  const requests: string[] = [];
  const [one, two] = ['One', 'Two'].map((title) => ({ id: title, slug: title, kind: 'game', title, description: 'Play.' }));
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    requests.push(path);
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/games') return route.fulfill({ json: { items: [one], nextCursor: null } });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path === '/api/explore') return route.fulfill({ json: { items: [], nextCursor: null } });
    if (path === '/api/games/One' || path === '/api/games/Two')
      return route.fulfill({ json: path.endsWith('One') ? one : two });
    if (path.endsWith('/similar')) return route.fulfill({ json: path.includes('One') ? [two] : [one] });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    return route.fulfill({ json: [] });
  });
  const heading = (name: string) => page.getByRole('heading', { level: 1, name, exact: true });
  await page.goto('/games');
  await page.getByRole('link', { name: 'One', exact: true }).click();
  await expect(heading('One')).toBeVisible();
  await page.getByTestId('similar-games').getByRole('link', { name: 'Two' }).first().click();
  await expect(heading('Two')).toBeVisible();
  await expect(heading('One')).toHaveCount(0);

  requests.length = 0;
  const seen = await goBack(page, () => [document.querySelector('h1')?.textContent?.trim(), document.title]);
  expect(seen.slice(1)).toEqual(Array(seen.length - 1).fill(['One', 'One · Ayrport']));
  await page.goForward();
  await expect(heading('Two')).toBeVisible();
  await expect(page).toHaveTitle('Two · Ayrport');
  // What it is leads to the list of its kind.
  await page.getByRole('link', { name: 'Game', exact: true }).click();
  await expect(page).toHaveURL('/games');
  expect(requests.filter((path) => /games(\/(One|Two))?$/.test(path))).toEqual([]);
});
