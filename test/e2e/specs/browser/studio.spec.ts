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
    '/api/workspaces/team/games': { items: [game], nextCursor: null },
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

test('the search for a title is there again after opening one, and leaves a new draft alone', async ({ context, page }) => {
  await studio(context);
  const asked: string[] = [];
  const titles = Array.from({ length: 45 }, (_, i) => ({ ...initial, id: `g-${i + 1}`, slug: `orbit-${i + 1}`, title: `Orbit ${i + 1}` }));
  await context.route('**/api/workspaces/team/games?*', route => {
    const query = new URL(route.request().url()).searchParams;
    asked.push(query.toString());
    const found = titles.filter(title => title.title.toLowerCase().includes(query.get('q') ?? ''));
    const from = Number(query.get('cursor') ?? 0);
    const next = from + Number(query.get('limit'));
    return route.fulfill({ json: { items: found.slice(from, next), nextCursor: next < found.length ? String(next) : null } });
  });
  await page.goto('/w/arcade');
  const cards = page.getByTestId('studio-title');
  await expect(cards).toHaveCount(20);
  await page.getByRole('button', { name: 'More titles' }).click();
  await expect(cards).toHaveCount(40);
  await page.getByRole('button', { name: 'More titles' }).press('Enter');
  await expect(cards).toHaveCount(45);
  // The button is gone: the keyboard goes on with the first title it brought.
  await expect(cards.nth(40).getByRole('link')).toBeFocused();

  await page.locator('#game-title').fill('A new one');
  await page.getByRole('searchbox', { name: 'Search your titles' }).fill('orbit 4');
  await expect(cards).toHaveCount(7);
  await page.getByLabel('Status').selectOption('Published');
  await expect(page).toHaveURL('/w/arcade?q=orbit%204&state=Published');
  await expect.poll(() => asked.at(-1)).toBe('q=orbit+4&state=Published&limit=20');
  await expect(page.locator('#game-title')).toHaveValue('A new one');

  await page.locator('#game-title').fill('');
  await page.locator('#game-slug').fill('');
  await cards.first().getByRole('link').click();
  await expect(page).toHaveURL(/games\/g-4$/);
  await page.goBack();
  await expect(cards).toHaveCount(7);
  await expect(page.getByRole('searchbox', { name: 'Search your titles' })).toHaveValue('orbit 4');
  await expect(page.getByLabel('Status')).toHaveValue('Published');
  await expect(cards.first().getByRole('link')).toBeFocused();

  // Far down a long list, the way back leads to the title that was open.
  await page.getByRole('searchbox', { name: 'Search your titles' }).fill('');
  await page.getByRole('button', { name: 'More titles' }).click();
  await cards.nth(33).getByRole('link').click();
  await expect(page).toHaveURL(/games\/g-34$/);
  await page.getByRole('link', { name: 'Creator studio' }).click();
  await expect(page).toHaveURL('/w/arcade?state=Published');
  await expect(cards).toHaveCount(40);
  await expect(cards.nth(33).getByRole('link')).toBeFocused();
  await expect(cards.nth(33)).toBeInViewport();
});
