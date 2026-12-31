import { expect, test, type BrowserContext } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const path = '/w/arcade/works/g-1';
const api = '/api/workspaces/team/works/g-1';
const initial = {
  id: 'g-1', workspaceId: 'team', slug: 'orbit', title: 'Orbit', description: 'A game', audience: 'Team',
  isPublished: true, isHidden: false, hasValidatedRelease: true, activeReleaseId: 'build-1',
  content: { audience: 'everyone', notes: [] }, stateToken: 'first',
};
/** Its version, as the studio lists it. */
const version = {
  id: 'build-1', version: '1.2', createdAt: '2026-11-19T10:00:00Z', title: initial.title, content: initial.content,
  fingerprint: 'a'.repeat(64), sha256: 'a'.repeat(64), bytes: 2_000, packageBytes: 1_000,
};

async function studio(context: BrowserContext) {
  await signedIn(context);
  const work = { ...initial };
  const writes: (typeof work)[] = [];
  const responses: Record<string, unknown> = {
    '/api/config': config(),
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    '/api/workspaces/team/usage': { works: 1, publishedWorks: 1, retainedBytes: 10, deliveredBytesThisMonth: 0, limits: {} },
    '/api/workspaces/team/works': { items: [work], nextCursor: null, total: 1 },
    [api]: work,
    [api + '/stats']: { plays: 0, daily: [], allTimePlays: 0, days: 30, signedInPlays: 0, players: 0, releases: [] },
    [api + '/achievements']: { achievements: [] },
    [api + '/media']: { items: [] },
    [api + '/retention']: { builds: null, releases: [] },
    [api + '/releases']: [version],
  };
  await context.route('**/api/**', async route => {
    const request = route.request();
    const url = new URL(request.url()).pathname;
    if (request.method() === 'PUT' && url === api) {
      const body = request.postDataJSON();
      writes.push(body);
      if (body.stateToken !== work.stateToken) {
        await route.fulfill({ status: 409, json: { code: 'work-conflict' } });
        return;
      }
      Object.assign(work, body, { stateToken: 'version-' + writes.length });
    }
    await route.fulfill({ json: responses[url] ?? [] });
  });
  return { writes, work };
}

test('the statistics of a music artifact count plays and show its seller what it earned', async ({ context, page }) => {
  const { work } = await studio(context);
  Object.assign(work, { creatorSales: true, audience: 'Public', paid: true, price: 450, description: 'An ambient soundscape' });
  const daily = Array.from({ length: 30 }, (_, i) => ({
    day: new Date(Date.UTC(2026, 10, i + 1)).toISOString().slice(0, 10),
    plays: i === 0 ? 4 : 5, signedInPlays: 2, players: 2,
  }));
  await page.route('**' + api + '/stats?*', route => route.fulfill({ json: {
    days: 30, plays: daily.reduce((sum, day) => sum + day.plays, 0), daily, allTimePlays: 412, signedInPlays: 60, players: 41, returningPlayers: 9,
    releases: [{
      releaseId: version.id, version: version.version, createdAt: version.createdAt, plays: 149,
      medianSeconds: null, medianLoadMilliseconds: null, playsWithErrors: 0,
    }],
    sources: [{ name: 'explore', plays: 90 }, { name: 'example.org', plays: 59 }],
    devices: [{ name: 'phone', plays: 100 }, { name: 'computer', plays: 49 }], errors: [], playTime: null, loadTime: null,
  } }));
  await page.route('**/api/works/g-1/listing/sales?*', route => route.fulfill({ json: { sales: [{
    kind: 'sale', currency: 'usd', period: { count: 12, returned: 1, net: 4950, share: 4455 }, allTime: { count: 31, returned: 2, net: 13050, share: 11745 },
  }] } }));
  await page.goto(path);
  await page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(page.getByRole('heading', { name: 'Plays', exact: true })).toBeVisible();
  await expect(page.getByTestId('plays-total')).toHaveText('149');
  await expect(page.getByTestId('plays-all-time')).toHaveText('412');
  await expect(page.getByTestId('plays-players')).toHaveText('41');
  await expect(page.getByTestId('plays-builds')).toContainText(version.version);
  await expect(page.getByTestId('sale')).toContainText('$44.55');
  await expect(page.getByTestId('sale')).toContainText('$117.45');
  await expect(page.getByTestId('plays-sources')).toContainText('example.org');
});

test('an owner gives a draft a price and publishes it, and its sale waits for the review', async ({ context, page }) => {
  const { writes, work } = await studio(context);
  Object.assign(work, { creatorSales: true, audience: 'Private', isPublished: false });
  const policy = { minimumCents: 99, maximumCents: 19999, basisPoints: 1000, payoutCents: 2500, holdDays: 14 };
  let seller = 'apply';
  await page.route('**/api/works/g-1/listing', route => route.fulfill({ json: {
    state: work.isPublished ? 'pending' : 'new', version: 'build-1', policy, seller,
  } }));
  await page.route('**' + api + '/publication', route => {
    work.isPublished = route.request().postDataJSON().published;
    return route.fulfill({ json: work });
  });
  await page.goto(path);
  await page.getByRole('button', { name: /Set the price and who can open it/ }).click();
  await expect(page.locator('#who')).toHaveValue('Public');
  await page.getByRole('radio', { name: 'Paid' }).check();
  await expect(page.locator('#who')).toHaveCount(0);
  const amount = page.getByLabel('Price in US dollars');
  await amount.fill('0.50');
  await expect(page.getByText('Enter an amount from $0.99 to $199.99, such as 3.00.')).toBeVisible();
  await amount.fill('5.05');
  await expect(page.getByText('You get $4.54 of each sale')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Open the application' })).toHaveAttribute('href', /marketplace\?view=sell/);
  const publish = page.getByRole('button', { name: 'Publish artifact' });
  await expect(publish).toBeDisabled();
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(() => writes[0]).toMatchObject({ audience: 'Public', paid: true, price: 505 });
  seller = 'ready';
  await page.reload();
  await expect(publish).toBeEnabled();
  await publish.click();
  await expect(page.getByRole('heading', { name: 'In review' })).toBeVisible();
  await expect(page.getByText('The sale starts by itself once it is approved')).toBeVisible();
});

test('an edit in a stale tab preserves the newly restricted audience', async ({ context, page }) => {
  const { writes, work } = await studio(context);
  const other = await context.newPage();
  const shop = 'https://shop.example/orbit';
  await Promise.all([page.goto(path), other.goto(path)]);
  await page.locator('#support-url').fill(shop);
  await other.locator('#who').selectOption('People');
  await other.getByRole('button', { name: 'Update live listing' }).click();
  await expect(other.getByRole('alertdialog')).toContainText('Only the people you invite');
  expect(writes).toHaveLength(0);
  await other.getByRole('button', { name: 'Save and change it' }).click();
  await expect(other.getByTestId('people')).toBeVisible();

  const save = page.getByRole('button', { name: 'Update live listing' });
  await save.click();
  await expect(page.locator('form').getByRole('alert')).toContainText('This artifact changed.');
  await expect(save).toBeDisabled();
  await expect(page.locator('#support-url')).toHaveValue(shop);
  expect(writes[1].stateToken).toBe('first');
  await page.getByRole('button', { name: 'Keep my edits' }).click();
  await expect(page.locator('#who')).toHaveValue('People');
  await save.click();
  await expect.poll(() => work).toMatchObject({ audience: 'People', supportUrl: shop });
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
  await page.getByRole('link', { name: 'Manage Orbit' }).click();
  const link = page.locator('#support-url');
  await link.fill('https://shop.example/draft');
  await page.getByRole('button', { name: 'Update live listing' }).click();
  await expect(link).toBeDisabled();
  await expect(page.locator('#who')).toBeDisabled();
  release();
  await expect(page.locator('form').getByRole('alert')).toContainText('no longer have access');
  await expect(link).toBeEnabled();
  await page.goBack();
  await page.getByRole('button', { name: 'Stay' }).click();
  await expect(page).toHaveURL(path);
  await expect(link).toHaveValue('https://shop.example/draft');
  await page.goBack();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Leave' }).click();
  await expect(page).toHaveURL('/w/arcade');
  await expect(page.getByRole('link', { name: 'Manage Orbit' })).toBeVisible();
});

test('a long list of titles has pages, and is where it was after opening one', async ({ context, page }) => {
  await studio(context);
  const asked: string[] = [];
  const titles = Array.from({ length: 912 }, (_, i) => ({
    ...initial, id: `g-${i + 1}`, slug: `orbit-${i + 1}`, title: `Orbit ${i + 1}`, isPublished: i % 2 === 0
  }));
  await context.route('**/api/workspaces/team/works?*', route => {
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
  await page.getByRole('searchbox', { name: 'Search your titles' }).fill('orbit 4');
  await expect(count).toHaveText('1–20 of 111 titles');
  await page.getByLabel('Status').selectOption('Published');
  await expect(count).toHaveText('1–20 of 55 titles');
  await expect(page).toHaveURL('/w/arcade?q=orbit%204&state=Published');
  expect(asked.at(-1)).toBe('q=orbit+4&state=Published&page=1&limit=20');

  // The way back leads to the page, and on it to the title that was open.
  await above.getByRole('link', { name: 'Page 2' }).click();
  await expect(count).toHaveText('21–40 of 55 titles');
  const opened = cards.nth(13);
  const name = await opened.getByRole('heading').innerText();
  for (const back of [() => page.goBack(), () => page.getByRole('link', { name: 'Creator studio' }).click()]) {
    await opened.getByRole('link').click();
    await expect(page).toHaveURL(/works\/g-\d+$/);
    await back();
    await expect(page).toHaveURL('/w/arcade?q=orbit%204&state=Published&page=2');
    await expect(page.getByRole('searchbox', { name: 'Search your titles' })).toHaveValue('orbit 4');
    await expect(page.getByLabel('Status')).toHaveValue('Published');
    await expect(opened.getByRole('heading')).toHaveText(name);
    await expect(opened.getByRole('link')).toBeFocused();
    await expect(opened).toBeInViewport();
  }
});
