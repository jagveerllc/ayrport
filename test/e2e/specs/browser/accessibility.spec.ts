// axe on the pages that need several titles, collections or previews before they show anything.
import { expect, test } from '@playwright/test';
import { expectAccessible } from '../../lib/axe.ts';
import { config, signedIn } from '../../lib/browser-app.ts';
import { screenshot } from '../../lib/images.ts';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const titles = ['Verse', 'Seascape', 'Orbit'].map((title, i) => ({
  id: id(i + 1), slug: title.toLowerCase(), kind: 'game', title, description: 'A quiet morning.', tags: [],
  artifact: { action: 'view', categories: ['illustration'] },
}));
const collection = {
  id: id(9), title: 'Quiet evenings', introduction: 'Things to try.', visibility: 'public', mine: true, hidden: false,
  maker: null, color: '#2f6fed', cover: null, works: 3, kinds: ['game'], peek: [],
};
const preview = {
  kind: 'game', gameId: id(1), gameletId: 'dawn', revisionId: 'r-1', mode: 'view', slug: 'dawn', title: 'At dawn',
  gameTitle: 'Verse', gameSlug: 'verse', objective: 'Watch the sun rise.', durationSeconds: 20, cover: null,
  counts: { plays: 0, likes: 3, comments: 0 }, liked: false, discussionEnabled: true, completed: false,
  achievementId: null, warmupAllowed: false,
};
const team = { id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true };
const project = '/api/workspaces/team/games/' + id(1);
const site = config();

test('the shelves, a feed with previews and the workspace pass axe', async ({ page }) => {
  test.setTimeout(180_000);
  await signedIn(page);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const frame = (nonce: string) => ({
    contentOrigin: 'https://frame.example.test', bridgeNonce: nonce, expiresAt: '2040-01-01T00:00:00Z', canSave: false,
    embedUrl: 'https://frame.example.test/__gamelet#ticket=test',
  });
  const responses: Record<string, unknown> = {
    '/api/config': { ...site, settings: { ...site.settings, projectsEnabled: true, artifactStudioEnabled: true } },
    '/api/workspaces': [team],
    '/api/jams': { items: [], canManage: false },
    '/api/games': { items: titles, nextCursor: null },
    '/api/bookmarks': titles,
    '/api/collections': { items: [collection], nextCursor: null, total: 1, colors: ['blue'] },
    [`/api/collections/${collection.id}`]: {
      ...collection, revision: 1, coverId: null, upload: null, items: titles.map((work) => ({ work, note: 'After rain.' })),
    },
    '/api/explore': { items: [preview], nextCursor: null },
    [`/api/games/${id(1)}/gamelets`]: [preview],
    [`/api/games/${id(1)}/gamelets/dawn/launch`]: {
      ...frame('test_nonce_0123456789'), launchId: 'l-1', entry: 'project', mode: 'view', slug: 'dawn', releaseId: 'release-1',
    },
    [project]: { ...titles[0], workspaceId: 'team', activeReleaseId: 'v-1' },
    [project + '/releases']: [{ id: 'v-1', sha256: 'a'.repeat(64), createdAt: '2026-11-19T10:00:00Z', version: '1.0' }],
    [project + '/builds']: {
      id: id(7), embedUrl: `https://t-${id(7).replaceAll('-', '')}.example.test/__launch#ticket=${'e'.repeat(64)}`,
      expiresAt: '2040-01-01T00:00:00Z',
    },
  };
  await page.route('**/api/**', (route) => {
    const { pathname } = new URL(route.request().url());
    if (pathname.includes('/media/')) return route.fulfill({ contentType: 'image/png', body: Buffer.from(screenshot()) });
    if (pathname === project + '/draft') return route.fulfill({
      json: {
        releaseId: null, revision: 'r1',
        content: { kit: 'artifact-v1', recipe: 'static-v1', files: [{ path: 'index.html', text: '<h1>Waves</h1>' }] },
      },
      headers: { 'X-Ayrport-Release-Revision': '1' },
    });
    return route.fulfill({ json: responses[pathname] ?? [] });
  });
  await page.route('https://*.example.test/__*', (route) => route.fulfill({
    contentType: 'text/html',
    body: `<script>
      const params = new URLSearchParams(location.hash.slice(1));
      parent.postMessage({ type: 'ayrport.gamelet.v1', event: 'ready', nonce: params.get('ayrport_nonce'),
        payload: { audio: false } }, params.get('ayrport_origin'));
    </script>`,
  }));

  for (const [state, path, content] of [
    ['a collection', `/collections/${collection.id}`, 'Seascape'],
    ['the editor of a collection', `/collections/${collection.id}/edit`, 'Seascape'],
    ["a person's own collections", '/collections?mine=true', 'Quiet evenings'],
    ['what a person saved', '/saved', 'Seascape'],
    ['the feed', '/explore', 'At dawn'],
  ]) {
    await page.goto(path);
    await expect(page.getByText(content).first()).toBeAttached();
    await expectAccessible(page, state);
  }
  await page.getByTestId('explore-comments').click();
  await expect(page.getByRole('dialog', { name: 'Comments on Verse' })).toBeVisible();
  await expectAccessible(page, 'the comments of a preview');

  await page.goto(`/w/arcade/games/${id(1)}/edit`);
  await page.getByRole('button', { name: 'Test', exact: true }).click();
  await expect(page.locator('iframe[title="Private preview"]')).toBeVisible();
  await expectAccessible(page, 'a private preview');
  await page.getByRole('button', { name: 'Save version' }).click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await expectAccessible(page, 'the question before a version is saved');
  await page.getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('button', { name: 'Examples' }).click();
  await page.getByRole('button', { name: /Paper Lighthouse/ }).click();
  await expect(page.getByRole('alertdialog')).toBeVisible();
  await expectAccessible(page, 'the question before an example replaces the draft');
});
