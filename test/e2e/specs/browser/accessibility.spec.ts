// axe on the pages that need several titles, collections or previews before they show anything.
import { expect, test } from '@playwright/test';
import { expectAccessible } from '../../lib/axe.ts';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { config, signedIn } from '../../lib/browser-app.ts';
import { screenshot } from '../../lib/images.ts';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const titles = ['Verse', 'Seascape', 'Orbit'].map((title, i) => ({
  id: id(i + 1), slug: title.toLowerCase(), title, description: 'A quiet morning.', tags: [],
  action: 'view', categories: ['picture'], maker: { handle: 'ada', displayName: 'Ada' },
}));
const collection = {
  id: id(9), title: 'Quiet evenings', introduction: 'Things to try.', visibility: 'public', mine: true, hidden: false,
  maker: null, color: '#2f6fed', cover: null, works: 3, peek: [],
};
const preview = {
  workId: id(1), previewId: 'dawn', preview: 'dawn', mode: 'excerpt', title: 'At dawn',
  workTitle: 'Verse', workSlug: 'verse', maker: { handle: 'ada' }, objective: 'Watch the sun rise.', seconds: 20, cover: null,
  counts: { plays: 0, likes: 3, comments: 0 }, liked: false, discussionEnabled: true, completed: false,
  warmupAllowed: false,
};
const team = { id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true };
const project = '/api/workspaces/team/works/' + id(1);
const site = config();

test('the shelves, a feed with previews and the workspace pass axe', async ({ page }) => {
  test.setTimeout(180_000);
  await signedIn(page);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const responses: Record<string, unknown> = {
    '/api/config': { ...site, settings: { ...site.settings, projectsEnabled: true, artifactStudioEnabled: true } },
    '/api/workspaces': [team],
    '/api/jams': { items: [], canManage: false },
    '/api/works': { items: titles, nextCursor: null },
    '/api/bookmarks': titles,
    '/api/collections': { items: [collection], nextCursor: null, total: 1, colors: ['blue'] },
    [`/api/collections/${collection.id}`]: {
      ...collection, revision: 1, coverId: null, upload: null, items: titles.map((work) => ({ work, note: 'After rain.' })),
    },
    '/api/explore': { items: [preview], nextCursor: null },
    [`/api/works/${id(1)}/previews`]: [preview],
    [`/api/works/${id(1)}/launch`]: launchOf('https://g-ldawn.works.example.test', {
      preview: { id: 'dawn', mode: 'excerpt', title: 'At dawn', seconds: 20 },
    }),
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
  await serveWorks(page, 'https://g-l*.works.example.test', workPage('player.ready();', '<p>Waves</p>'));
  await page.route('https://t-*.example.test/**', (route) => route.fulfill({ contentType: 'text/html', body: '<h1>Waves</h1>' }));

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

  await page.goto(`/w/arcade/works/${id(1)}/edit`);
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

/** A title whose file says everything that the format has words for. */
const full = {
  ...titles[0], title: 'Moonlit harbor', color: '#0b3d5c', public: true, download: true, showsName: null as boolean | null, likes: 3, plays: 40,
  releasedAt: '2026-12-20T10:00:00Z',
  content: { audience: 'everyone', notes: ['A storm at sea'] },
  file: {
    id: 'org.example.harbor', version: '1.2.0', fingerprint: '0'.repeat(64), bytes: 1_250_000, source: false, language: 'en',
    translations: { de: { title: 'Hafen im Mondlicht', description: 'Ein ruhiger Morgen.' } },
    creators: [{ name: 'Ada', role: 'author', homepage: 'https://ada.example' }, { name: 'Ben', role: 'music' }],
    copyright: '© 2026 Ada', license: { spdx: 'CC-BY-4.0', text: '/api/works/1/license' }, cover: { alt: 'A harbor at night' },
    date: '2026-12-01', changes: 'A second chapter.', homepage: 'https://ada.example/harbor',
    basedOn: [{ title: 'Harbor sketches', creators: [{ name: 'Cleo' }], license: { spdx: 'CC0-1.0' } }],
    content: { audience: 'everyone', notes: ['A storm at sea'] },
    accessibility: { features: ['captions', 'keyboard'], hazards: ['none'], controls: ['fullKeyboardControl'], summary: 'Works with one hand.' },
    display: { layout: 'wide', inputs: ['keyboard', 'touch'], sound: 'optional', howTo: 'Arrow keys to walk.' },
    uses: ['saves', 'person'], requires: [] as string[], chapters: [{ id: 'one', title: 'Dusk' }, { id: 'two', title: 'Dawn' }],
  },
};

test('a title with all its file says, and every question before it starts, pass axe', async ({ page }) => {
  test.setTimeout(120_000);
  await signedIn(page);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  let work: object = full;
  await page.route('**/api/**', (route) => {
    const { pathname } = new URL(route.request().url());
    const answer: Record<string, unknown> = {
      '/api/config': site,
      '/api/makers/ada/works/verse': work,
      [`/api/works/${id(1)}/previews`]: [preview],
      [`/api/works/${id(1)}/launch`]: launchOf('https://g-lverse.works.example.test', { canSave: true }),
      [`/api/works/${id(1)}/comments`]: { items: [], nextCursor: null, comments: 0, enabled: true, canManage: false },
      [`/api/works/${id(1)}/achievements`]: { total: 0, achievements: [] },
    };
    return route.fulfill({ json: answer[pathname] ?? [] });
  });
  await serveWorks(page, 'https://g-l*.works.example.test', workPage('player.ready();', '<p>Waves</p>'));
  await page.goto('/u/ada/verse');
  await expect(page.getByTestId('download')).toBeVisible();
  await expect(page.getByTestId('name-for-work')).toBeVisible();
  await expectAccessible(page, 'the page of a title');
  await page.setViewportSize({ width: 320, height: 640 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
  await expectAccessible(page, 'the page of a title on a small phone');
  await page.setViewportSize({ width: 1280, height: 800 });

  const { file } = full;
  for (const [state, shows, change] of [
    ['the question for the name', page.getByTestId('start-name'), {}],
    ['a title that needs what is not there', page.getByTestId('start-missing'), { file: { ...file, requires: ['example.org:printer'] } }],
    ['a notice before flashes', page.getByRole('heading', { name: 'Before you open' }), { file: { ...file, accessibility: { ...file.accessibility, hazards: ['flashing'] } } }],
    ['the player', page.getByTestId('work-frame'), { showsName: false }],
  ] as const) {
    work = { ...full, ...change };
    await page.goto('/u/ada/verse/open');
    await expect(shows).toBeVisible();
    await expectAccessible(page, state);
  }
});
