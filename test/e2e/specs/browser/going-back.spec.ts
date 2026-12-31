import { expect, test, type Page } from '@playwright/test';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { config, goBack, signedIn } from '../../lib/browser-app.ts';

const origin = 'https://g-l0123.works.example.test';
const book = {
  id: 'book', slug: 'book', title: 'Crossings', description: 'Six letters.', action: 'read', categories: ['story'],
  maker: { handle: 'ada', displayName: 'Ada' },
};
const services = '**/api/works/book/services?*';

/** A story that keeps the place at the start of each chapter, and once more when it is closed. */
const reader = workPage(`
  const save = (chapter) => player.saves.save('main', { chapter }).catch(() => undefined);
  player.on('closing', () => save('two'));
  save('one');
  player.ready();`, '<h1>The sea</h1>');

/** What was asked and saved. The last bookmark, chapter two, waits until it is released. */
async function setup(page: Page) {
  const saves: string[] = [];
  const requests: string[] = [];
  let release = () => {};
  const held = new Promise<void>((resolve) => { release = resolve; });
  await signedIn(page);
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    requests.push(path);
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/makers/ada/works/book' || path === '/api/works/book') return route.fulfill({ json: book });
    if (path === '/api/works/book/launch') return route.fulfill({ json: launchOf(origin, { canSave: true }) });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-20', challenge: null } });
    if (path === '/api/works') return route.fulfill({ json: { items: [book], nextCursor: null } });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    if (path.endsWith('/comments')) return route.fulfill({ json: { items: [], comments: 0, enabled: false } });
    return route.fulfill({ json: [] });
  });
  await page.route(services, async (route) => {
    const { service, with: given } = route.request().postDataJSON();
    if (service !== 'saves.save') return route.fulfill({ status: 404, json: { code: 'not-found' } });
    if (given.data.chapter === 'two') await held;
    saves.push(given.data.chapter);
    return route.fulfill({ json: { result: {
      slot: 'main', revision: saves.length, savedAt: '2026-12-20T10:00:00Z', savedBy: '1.0.0',
    } } });
  });
  await serveWorks(page, origin, reader);
  return { saves, requests, release };
}

test('leaving a story shows its page at once, and its last bookmark still arrives', async ({ page }) => {
  const { saves, requests, release } = await setup(page);
  await page.goto('/artifacts');
  await page.getByRole('link', { name: 'Crossings' }).first().click();
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect(page.getByTestId('work-frame')).toBeVisible();
  await expect.poll(() => saves).toEqual(['one']);

  // The first frame may still belong to the story. After it there is only its page to be seen, however long the save takes.
  const seen = await goBack(page, () => ({
    heading: document.querySelector('app-work-detail h1')?.textContent?.trim(),
    player: getComputedStyle(document.querySelector('app-play')!).opacity,
    title: document.title,
  }));
  expect(seen.slice(1)).toEqual(Array(seen.length - 1).fill({ heading: 'Crossings', player: '0.001', title: 'Crossings · Ayrport' }));
  expect(saves).toEqual(['one']);
  release();
  await expect(page.locator('app-play')).toHaveCount(0);
  expect(saves).toEqual(['one', 'two']);
  expect(requests.filter((path) => path === '/api/makers/ada/works/book')).toHaveLength(2);
});

test('the link out of a story goes back, so that Back doesn’t open the story again', async ({ page }) => {
  (await setup(page)).release();
  await page.goto('/artifacts');
  await page.getByRole('link', { name: 'Crossings' }).first().click();
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect(page.getByTestId('work-frame')).toBeVisible();
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await expect(page).toHaveURL('/u/ada/book');
  await page.goBack();
  await expect(page).toHaveURL('/artifacts');
  // From an address of its own there is nothing to go back to: the story's page takes its place.
  await page.goto('/u/ada/book/open');
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await expect(page.getByRole('heading', { name: 'Crossings' })).toBeVisible();
  await expect(page.locator('app-play')).toHaveCount(0);
  await expect(page).toHaveURL('/u/ada/book');
  await page.goBack();
  await expect(page).toHaveURL('/artifacts');
});

test('a story that could not save its place asks before it is left', async ({ page }) => {
  await setup(page);
  await page.route(services, (route) => route.fulfill({ status: 503, json: {} }));
  await page.goto('/u/ada/book');
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect(page.getByText('Not saved')).toBeVisible();
  await page.getByRole('link', { name: 'Artifact details' }).click();
  const question = page.getByRole('alertdialog');
  await question.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL('/u/ada/book/open');
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await question.getByRole('button', { name: 'Leave artifact' }).click();
  await expect(page).toHaveURL('/u/ada/book');
});

test('a last bookmark that is lost after leaving is said on the next page', async ({ page }) => {
  const { saves } = await setup(page);
  await page.route(services, (route) => route.request().postDataJSON().with.data?.chapter === 'two'
    ? route.fulfill({ status: 503, json: {} }) : route.fallback());
  await page.goto('/u/ada/book');
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect.poll(() => saves).toEqual(['one']);
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await expect(page.getByRole('heading', { name: 'Crossings' })).toBeVisible();
  await expect(page.getByText('Your latest progress in Crossings may not be saved.')).toBeVisible();
});

test('Back and Forward restore neighboring artifact pages without refetching', async ({ page }) => {
  const requests: string[] = [];
  const [one, two] = ['One', 'Two'].map((title) => ({ id: title, slug: title, title, description: 'Play.', action: 'play', categories: ['game'],
    maker: { handle: 'ada', displayName: 'Ada' } }));
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    requests.push(path);
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-20', challenge: null } });
    if (path === '/api/works') return route.fulfill({
      json: { items: route.request().url().includes('featured') ? [] : [one], nextCursor: null },
    });
    if (path.endsWith('/comments')) return route.fulfill({ json: { items: [], comments: 0, enabled: false } });
    if (path === '/api/explore') return route.fulfill({ json: { items: [], nextCursor: null } });
    if (/^\/api\/makers\/ada\/works\/(One|Two)$/.test(path))
      return route.fulfill({ json: path.endsWith('One') ? one : two });
    if (path.endsWith('/similar')) return route.fulfill({ json: path.includes('One') ? [two] : [one] });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    return route.fulfill({ json: [] });
  });
  const heading = (name: string) => page.getByRole('heading', { level: 1, name, exact: true });
  await page.goto('/artifacts');
  await page.getByRole('link', { name: 'One', exact: true }).click();
  await expect(heading('One')).toBeVisible();
  await page.getByTestId('similar-works').getByRole('link', { name: 'Two' }).first().click();
  await expect(heading('Two')).toBeVisible();
  await expect(heading('One')).toHaveCount(0);

  requests.length = 0;
  const seen = await goBack(page, () => [document.querySelector('h1')?.textContent?.trim(), document.title]);
  expect(seen.slice(1)).toEqual(Array(seen.length - 1).fill(['One', 'One · Ayrport']));
  await page.goForward();
  await expect(heading('Two')).toBeVisible();
  await expect(page).toHaveTitle('Two · Ayrport');
  // The artifact link returns to the shared catalog.
  await page.getByRole('link', { name: 'Artifact', exact: true }).click();
  await expect(page).toHaveURL('/artifacts');
  expect(requests.filter((path) => /works(\/(One|Two))?$/.test(path))).toEqual([]);
});
