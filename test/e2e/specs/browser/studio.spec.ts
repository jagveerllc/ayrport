import { expect, test, type BrowserContext } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const path = '/w/arcade/games/g-1';
const api = '/api/workspaces/team/games/g-1';
const initial = {
  id: 'g-1', kind: 'game', workspaceId: 'team', slug: 'orbit', title: 'Orbit', description: 'A game', audience: 'Team',
  isPublished: true, isHidden: false, hasValidatedRelease: true, activeReleaseId: 'build-1',
  metadataRevision: 1, liveMetadataRevision: 1, stateToken: 'first',
};

async function studio(context: BrowserContext) {
  await signedIn(context);
  const game = { ...initial };
  const writes: (typeof game)[] = [];
  const responses: Record<string, unknown> = {
    '/api/config': config(),
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    '/api/workspaces/team/usage': { games: 1, publishedGames: 1, retainedBytes: 10, deliveredBytesThisMonth: 0, limits: {} },
    '/api/workspaces/team/games': { items: [game], nextCursor: null, total: 1 },
    [api]: game,
    [api + '/stats']: { plays: 0, daily: [], allTimePlays: 0, days: 30, signedInPlays: 0, players: 0, releases: [] },
    [api + '/achievements']: { achievements: [] },
    [api + '/media']: { items: [] },
    [api + '/retention']: { builds: null, releases: [] },
    [api + '/releases']: [{ id: 'build-1', sha256: 'a'.repeat(64), createdAt: '2026-11-19T10:00:00Z' }],
  };
  await context.route('**/api/**', async route => {
    const request = route.request();
    const url = new URL(request.url()).pathname;
    if (request.method() === 'PUT' && url === api) {
      const body = request.postDataJSON();
      writes.push(body);
      if (body.stateToken !== game.stateToken) {
        await route.fulfill({ status: 409, json: { code: 'game-conflict' } });
        return;
      }
      Object.assign(game, body, { stateToken: 'version-' + writes.length });
    }
    await route.fulfill({ json: responses[url] ?? [] });
  });
  return { writes, game };
}

test('a Studio owner submits a license against the active release and inspects the independent tip', async ({ context, page }) => {
  const { game } = await studio(context);
  Object.assign(game, { creatorSales: true, audience: 'Public' });
  const policy = { minimumCents: 99, maximumCents: 19999, basisPoints: 1000, payoutCents: 2500, holdDays: 14 };
  const listing = '/api/games/g-1/listing';
  await page.route('**' + listing + '/status', route => route.fulfill({ json: {
    ...route.request().postDataJSON(), state: 'new', revision: 0, version: game.activeReleaseId,
    label: game.title, amount: 0, policy,
  } }));
  await page.route('**' + listing, route => route.fulfill({ json: {
    ...route.request().postDataJSON(), state: 'pending', label: game.title, revision: 1, policy,
  } }));
  await page.goto(path);
  await page.getByRole('tab', { name: 'Sales and tips' }).click();
  await expect(page.getByText(/Gamelets are always free/)).toBeVisible();
  await expect(page.getByRole('link', { name: /Open seller settings/ })).toHaveAttribute('href', /marketplace\?view=sell/);
  const amount = page.getByLabel('License price (USD)');
  await amount.fill('5.05');
  await expect(page.getByText('$4.54', { exact: true })).toBeVisible();
  const request = page.waitForRequest('**' + listing);
  await page.getByRole('button', { name: 'Submit for review' }).click();
  expect((await request).postDataJSON()).toEqual({ kind: 'sale', amount: 505, action: 'submit', revision: 0, version: 'build-1' });
  await expect(page.getByRole('heading', { name: 'In review' })).toBeVisible();
  await page.getByRole('button', { name: 'Optional tip' }).click();
  await expect(page.getByLabel('Tip amount (USD)')).toHaveValue('');
});

test('a title edit in a stale tab preserves the newly restricted audience', async ({ context, page }) => {
  const { writes, game } = await studio(context);
  const other = await context.newPage();
  await Promise.all([page.goto(path), other.goto(path)]);
  await page.locator('#title').fill('New title');
  await other.locator('#description').fill('New description');
  await other.locator('#audience').selectOption('People');
  await other.getByRole('button', { name: 'Save details' }).click();
  await expect(other.getByRole('alertdialog')).toContainText('Only invited players');
  expect(writes).toHaveLength(0);
  await other.getByRole('button', { name: 'Save and change access' }).click();
  await expect(other.getByTestId('people')).toBeVisible();

  const save = page.getByRole('button', { name: 'Save details' });
  await save.click();
  await expect(page.locator('form').getByRole('alert')).toContainText('Published · People');
  await expect(save).toBeDisabled();
  await expect(page.locator('#title')).toHaveValue('New title');
  expect(writes[1].stateToken).toBe('first');
  await page.getByRole('button', { name: 'Keep my edits' }).click();
  await expect(page.locator('#description')).toHaveValue('New description');
  await expect(page.locator('#audience')).toHaveValue('People');
  await save.click();
  await expect(page.getByRole('heading', { name: 'New title' })).toBeVisible();
  expect(game).toMatchObject({ audience: 'People', description: 'New description', title: 'New title' });
  expect(writes[2].stateToken).toBe('version-1');
});

test('a slow, refused save retains the draft and Stay preserves the original history entry', async ({ context, page }) => {
  await studio(context);
  let release!: () => void;
  const pending = new Promise<void>(resolve => { release = resolve; });
  await page.route('**' + api, async route => {
    if (route.request().method() !== 'PUT') return route.fallback();
    await pending;
    await route.fulfill({ status: 403, json: { code: 'publisher-role-required' } });
  });
  await page.goto('/w/arcade');
  await page.getByRole('link', { name: /Manage game/ }).click();
  const title = page.locator('#title');
  await title.fill('Draft title');
  await page.getByRole('button', { name: 'Save details' }).click();
  await expect(title).toBeDisabled();
  await expect(page.locator('#audience')).toBeDisabled();
  release();
  await expect(page.locator('form').getByRole('alert')).toContainText('no longer have access');
  await expect(title).toBeEnabled();
  await page.goBack();
  await page.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL(path);
  await expect(title).toHaveValue('Draft title');
  await page.goBack();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Leave' }).click();
  await expect(page).toHaveURL('/w/arcade');
  await expect(page.getByRole('link', { name: /Manage game/ })).toBeVisible();
});

test('a long list of titles has pages, and is where it was after opening one', async ({ context, page }) => {
  await studio(context);
  const asked: string[] = [];
  const titles = Array.from({ length: 912 }, (_, i) => ({
    ...initial, id: `g-${i + 1}`, slug: `orbit-${i + 1}`, title: `Orbit ${i + 1}`, isPublished: i % 2 === 0
  }));
  await context.route('**/api/workspaces/team/games?*', route => {
    const query = new URL(route.request().url()).searchParams;
    asked.push(query.toString());
    const found = titles.filter(title => title.title.toLowerCase().includes(query.get('q') ?? '') &&
      (!query.get('state') || title.isPublished === (query.get('state') === 'Published')));
    const [number, limit] = [Number(query.get('page')), Number(query.get('limit'))];
    return route.fulfill({ json: { items: found.slice((number - 1) * limit, number * limit), nextCursor: null, total: found.length } });
  });
  await page.goto('/w/arcade');
  const cards = page.getByTestId('studio-title');
  const count = page.getByTestId('titles-count');
  const above = page.getByRole('navigation', { name: 'Pages, above the titles' });
  const below = page.getByRole('navigation', { name: 'Pages, below the titles' });
  await expect(cards).toHaveCount(20);
  await expect(count).toHaveText('1–20 of 912 titles');
  await expect(above).toBeInViewport();
  await expect(above.getByRole('link', { name: 'Page 1', exact: true })).toHaveAttribute('aria-current', 'page');

  // With the keyboard, Enter turns page after page.
  const next = above.getByRole('link', { name: 'Next page' });
  await next.press('Enter');
  await expect(count).toHaveText('21–40 of 912 titles');
  await next.press('Enter');
  await expect(count).toHaveText('41–60 of 912 titles');
  await expect(next).toBeFocused();
  await expect(page).toHaveURL('/w/arcade?page=3');

  // From the end of the list, the next page starts at its top.
  await below.getByRole('link', { name: 'Page 46' }).click();
  await expect(count).toHaveText('901–912 of 912 titles');
  await expect(count).toBeFocused();
  await expect(count).toBeInViewport();
  await expect(cards.first()).toContainText('Orbit 901');
  await expect(next).toHaveAttribute('aria-disabled', 'true');
  await page.goBack();
  await expect(cards.first()).toContainText('Orbit 41');
  await expect(page).toHaveURL('/w/arcade?page=3');

  // Another search or filter starts at its first page.
  await page.locator('#game-title').fill('A new one');
  await page.getByRole('searchbox', { name: 'Search your titles' }).fill('orbit 4');
  await expect(count).toHaveText('1–20 of 111 titles');
  await page.getByLabel('Status').selectOption('Published');
  await expect(count).toHaveText('1–20 of 55 titles');
  await expect(page).toHaveURL('/w/arcade?q=orbit%204&state=Published');
  expect(asked.at(-1)).toBe('q=orbit+4&state=Published&page=1&limit=20');
  await expect(page.locator('#game-title')).toHaveValue('A new one');

  // The way back leads to the page, and on it to the title that was open.
  await page.locator('#game-title').fill('');
  await page.locator('#game-slug').fill('');
  await above.getByRole('link', { name: 'Page 2' }).click();
  await expect(count).toHaveText('21–40 of 55 titles');
  const opened = cards.nth(13);
  const name = await opened.getByRole('heading').innerText();
  for (const back of [() => page.goBack(), () => page.getByRole('link', { name: 'Creator studio' }).click()]) {
    await opened.getByRole('link').click();
    await expect(page).toHaveURL(/games\/g-\d+$/);
    await back();
    await expect(page).toHaveURL('/w/arcade?q=orbit%204&state=Published&page=2');
    await expect(page.getByRole('searchbox', { name: 'Search your titles' })).toHaveValue('orbit 4');
    await expect(page.getByLabel('Status')).toHaveValue('Published');
    await expect(opened.getByRole('heading')).toHaveText(name);
    await expect(opened.getByRole('link')).toBeFocused();
    await expect(opened).toBeInViewport();
  }
});
