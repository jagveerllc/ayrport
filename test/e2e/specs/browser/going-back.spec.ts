import { expect, test, type Page } from '@playwright/test';
import { config, goBack, signedIn } from '../../lib/browser-app.ts';

const origin = 'https://reader.example.test';
const book = {
  id: 'book', slug: 'book', kind: 'game', title: 'Crossings', description: 'Six letters.',
  artifact: { action: 'read', categories: ['story'] },
};
const launch = {
  embedUrl: origin + '/index.html#ticket=example', contentOrigin: origin, bridgeNonce: 'nonce_0123456789abc', canSave: true,
};
const autosave = '**/api/games/book/saves/autosave';

/** A reading project with the same progress bridge as other web releases. */
const reader = `<h1>The sea</h1><script>
  const params = new URLSearchParams(location.hash.slice(1));
  const send = (body) => parent.postMessage({
    protocol: 'ayrport.bridge', version: 2, nonce: params.get('ayrport_nonce'), ...body,
  }, params.get('ayrport_origin'));
  send({ type: 'request', id: 'one', method: 'save', payload: {
    slot: 'autosave', expectedRevision: null, data: { chapter: 'one' },
  } });
  send({ type: 'lifecycle', event: 'ready' });
</script>`;

async function setup(page: Page) {
  await signedIn(page);
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/games/book') return route.fulfill({ json: book });
    if (path === '/api/games/book/launch') return route.fulfill({ json: launch });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-20', challenge: null } });
    if (path === '/api/games') return route.fulfill({ json: { items: [book], nextCursor: null } });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    if (path.endsWith('/comments')) return route.fulfill({ json: { items: [], comments: 0, enabled: false } });
    return route.fulfill({ json: [] });
  });
  await page.route(autosave, (route) => route.request().method() === 'PUT'
    ? route.fulfill({ json: { slot: 'autosave', data: route.request().postDataJSON().data,
      revision: '"1"', updatedAt: '2026-12-20T10:00:00Z' } })
    : route.fulfill({ status: 404, json: { code: 'save-not-found' } }));
  await page.route(origin + '/**', (route) => route.fulfill({ contentType: 'text/html', body: reader }));
}

test('the link out of a story goes back, so that Back doesn’t open the story again', async ({ page }) => {
  await setup(page);
  await page.goto('/artifacts');
  await page.getByRole('link', { name: 'Crossings' }).first().click();
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect(page.getByTestId('game-frame')).toBeVisible();
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await expect(page).toHaveURL('/artifacts/book');
  await page.goBack();
  await expect(page).toHaveURL('/artifacts');
  // From an address of its own there is nothing to go back to: the story's page takes its place.
  await page.goto('/artifacts/book/open');
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await expect(page.getByRole('heading', { name: 'Crossings' })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL('/artifacts');
});

test('a story that could not save its place asks before it is left', async ({ page }) => {
  await setup(page);
  await page.route(autosave, (route) => route.request().method() === 'PUT'
    ? route.fulfill({ status: 503, json: {} }) : route.fallback());
  await page.goto('/artifacts/book');
  await page.getByRole('link', { name: 'Read', exact: true }).click();
  await expect(page.getByText('Not saved')).toBeVisible();
  await page.getByRole('link', { name: 'Artifact details' }).click();
  const question = page.getByRole('alertdialog');
  await question.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL('/artifacts/book/open');
  await page.getByRole('link', { name: 'Artifact details' }).click();
  await question.getByRole('button', { name: 'Leave artifact' }).click();
  await expect(page).toHaveURL('/artifacts/book');
});

test('Back and Forward restore neighboring artifact pages without refetching', async ({ page }) => {
  const requests: string[] = [];
  const [one, two] = ['One', 'Two'].map((title) => ({ id: title, slug: title, kind: 'game', title, description: 'Play.', artifact: { action: 'play', categories: ['game'] } }));
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    requests.push(path);
    if (path === '/api/config') return route.fulfill({ json: config() });
    if (path === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (path === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-20', challenge: null } });
    if (path === '/api/games') return route.fulfill({ json: { items: [one], nextCursor: null } });
    if (path.endsWith('/comments')) return route.fulfill({ json: { items: [], comments: 0, enabled: false } });
    if (path === '/api/explore') return route.fulfill({ json: { items: [], nextCursor: null } });
    if (path === '/api/games/One' || path === '/api/games/Two')
      return route.fulfill({ json: path.endsWith('One') ? one : two });
    if (path.endsWith('/similar')) return route.fulfill({ json: path.includes('One') ? [two] : [one] });
    if (path.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    return route.fulfill({ json: [] });
  });
  const heading = (name: string) => page.getByRole('heading', { level: 1, name, exact: true });
  await page.goto('/artifacts');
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
  // The artifact link returns to the shared catalog.
  await page.getByRole('link', { name: 'Artifact', exact: true }).click();
  await expect(page).toHaveURL('/artifacts');
  expect(requests.filter((path) => /games(\/(One|Two))?$/.test(path))).toEqual([]);
});
