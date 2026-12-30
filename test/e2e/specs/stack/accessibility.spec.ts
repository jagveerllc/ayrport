// axe on every page a person reaches, as someone who publishes, so every page has content:
// WCAG 2.2 A and AA and axe's best practices. Serious and critical violations fail, and so do headings that skip a
// level; the game's or story's own document (its frame, another origin the publisher controls) is left out.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { personalWorkspace } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { Assistant } from '../../lib/assistant.ts';
import { APP } from '../../lib/env.ts';
import { movingCircle, screenshot } from '../../lib/images.ts';
import { publishPublic, readyGame, unique } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { GAME_FRAME, play } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';
import { publishWork, uploadTrack, wav } from '../../lib/works.ts';

test.describe.configure({ mode: 'serial' });

const demo = new Api('demo');
const STORY_FRAME = '[data-testid="story-frame"]';
const TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];

/** Waits for the page to settle (loaded, no running animations), then fails on serious or critical violations in either theme. */
async function expectAccessible(page: Page, state: string): Promise<void> {
  await expect(page.locator('main')).toBeVisible();
  await expect(page.getByText(/^Loading/)).toHaveCount(0);
  for (const theme of ['light', 'dark']) {
    await page.evaluate((name) => { document.documentElement.dataset['theme'] = name; }, theme);
    await page.waitForFunction(() =>
      document.getAnimations().every((animation) => animation.playState !== 'running'));
    const results = await new AxeBuilder({ page })
      // Off by default: people who speak to their browser say the words they see.
      .options({ rules: { 'label-content-name-mismatch': { enabled: true } } })
      .withTags(TAGS).exclude(GAME_FRAME).exclude(STORY_FRAME).analyze();
    const serious = results.violations
      .filter(({ id, impact }) => impact === 'serious' || impact === 'critical' || id === 'heading-order')
      .map((violation) => `${violation.id} (${violation.impact}): ${violation.help}\n` +
        violation.nodes.map((node) => `    ${node.target.join(' ')}`).join('\n'));
    expect(serious, `${state} in the ${theme} theme at ${page.url()}`).toEqual([]);
  }
}

/** A phone held sideways: between the widths of a phone and of a tablet, where rows of buttons get too long. */
async function expectFitsBetweenWidths(page: Page, state: string): Promise<void> {
  const size = page.viewportSize()!;
  await page.setViewportSize({ width: 667, height: 375 });
  const wider = () => page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
  await expect.poll(wider, { message: `${state} is wider than a window of 667 px`, timeout: 5_000 }).toBeLessThanOrEqual(0);
  await page.setViewportSize(size);
}

async function visitAll(page: Page, pages: [string, string][]): Promise<void> {
  for (const [state, path] of pages) {
    await page.goto(APP + path);
    await expectAccessible(page, state);
    await expectFitsBetweenWidths(page, state);
  }
}

test('every page passes axe, menus open and at a phone width', async ({ browser }) => {
  const personal = await personalWorkspace(demo);
  const game = await publishPublic(demo, await readyGame(demo, personal.id, 'a11y'));
  const at = (hours: number) => new Date(Date.now() + hours * 3_600_000).toISOString();
  const jam = await demo.post<{ id: string }>('/jams', {
    title: 'A jam', theme: 'Rockets', description: '', startsAt: at(-1), endsAt: at(1), votingEndsAt: at(2),
  });
  await demo.call('PUT', `/jams/${jam.id}/entries/${game.id}`);
  const { context, page } = await signIn(browser, 'demo');
  await page.emulateMedia({ reducedMotion: 'reduce' });

  await visitAll(page, [
    ['Home', '/'],
    ['the games', '/games'],
    ['the stories', '/stories'],
    ['Explore', '/explore'],
    ['every kind of work', '/works'],
    ['what they follow', '/works?following=true'],
    ["a maker's page", `/u/${personal.slug}`],
    ['someone who is not here', '/u/nobody-here'],
    ['Collections', '/collections'],
    ['a new collection', '/collections/new'],
    ['what they saved', '/saved'],
    ["a game's page", `/games/${game.id}`],
    ['Game jams', '/jams'],
    ['a game jam with an entry', `/jams/${jam.id}`],
    ['Notifications', '/notifications'],
    ['My cloud saves', '/me/saves'],
    ['Your data', '/me/data'],
    ['Games shared with you', '/shares'],
    ['Settings', '/settings'],
    ['the settings of notifications', '/settings/notifications'],
    ['Feed and playback', '/settings/explore'],
    ['API keys', '/settings/api-keys'],
    ['Connect an assistant', '/connect'],
    ['the studio', `/w/${personal.slug}`],
    ["a game in the studio", `/w/${personal.slug}/games/${game.id}`],
    ["a workspace's settings", `/w/${personal.slug}/settings`],
    ['Publishing', `/w/${personal.slug}/settings/publishing`],
    ['storage and downloads', `/w/${personal.slug}/settings/files`],
    ['a page that does not exist', '/no-such-page'],
  ]);

  await page.goto(`${APP}/jams/${jam.id}`);
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await expect(page.getByTestId('jam-form')).toBeVisible();
  await expectAccessible(page, "an operator's form for a game jam");
  await demo.call('DELETE', `/jams/${jam.id}`);

  // The story editor, empty and with a story open.
  const story = await demo.post<{ id: string }>(`/workspaces/${personal.id}/games`, {
    slug: unique('a11y-story'), title: 'A story', description: 'Written in the page.', kind: 'story',
    story: { author: 'A. Writer', language: 'en', minutes: 5, credits: '', accessibility: [] },
  });
  await page.goto(`${APP}/w/${personal.slug}/games/${story.id}/write`);
  const example = page.getByRole('button', { name: 'Open the example' });
  await expect(example).toBeVisible();
  await expectAccessible(page, 'the story editor, empty');
  await example.click();
  await expect(page.getByTestId('scenes')).toBeVisible();
  await expectAccessible(page, 'the story editor');
  await page.getByRole('button', { name: 'Add a scene after this' }).click();
  await page.getByLabel('After this scene').selectOption('The reader decides');
  await expectAccessible(page, 'the story editor with things to do');
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByRole('alertdialog')).toBeVisible();
  await expectAccessible(page, 'the story editor, deleting a scene');

  await page.goto(APP + '/games');
  await page.getByTestId('user-menu').click();
  await expect(page.getByRole('menu')).toBeVisible();
  await expectAccessible(page, 'the account menu open');

  // A game with mature themes asks first. The choice counts for the player too.
  await demo.updateGame(personal.id, game.id, { suitability: 'mature', contentNotes: 'Rockets are lost.' });
  await page.goto(`${APP}/games/${game.id}`);
  await expect(page.getByText('Rockets are lost.')).toBeVisible();
  await expectAccessible(page, 'the content notice');
  await page.getByRole('button', { name: 'Show this game' }).click();
  await expect(page.getByRole('link', { name: 'Play', exact: true })).toBeVisible();

  // The player, with the game running (its frame excluded).
  await play(page, game.id);
  await expectAccessible(page, 'the player');
  await page.getByRole('button', { name: 'Comments' }).first().click();
  await expect(page.getByRole('dialog', { name: `Comments on ${game.title}` })).toBeVisible();
  await expectAccessible(page, "the player's comments");

  // What that play says in its studio.
  await page.goto(`${APP}/w/${personal.slug}/games/${game.id}`);
  await page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(page.getByTestId('plays-sources')).toBeVisible();
  await expectAccessible(page, "a game's statistics");

  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(APP + '/games');
  await expect(page.getByTestId('tab-bar')).toBeVisible();
  await expectAccessible(page, 'a phone width with the bar below');
  await page.setViewportSize({ width: 844, height: 390 });
  await page.getByRole('button', { name: 'Menu', exact: true }).click();
  await expect(page.locator('#app-menu')).toBeVisible();
  await expectAccessible(page, 'a phone on its side with the menu open');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(`${APP}/games/${game.id}`);
  await expectAccessible(page, "a game's page at a phone width");
  await context.close();
});

test('stories, poems, graphics, music and collections pass axe, for players and in the Studio', async ({ browser }) => {
  const personal = await personalWorkspace(demo);
  const poem = await publishWork(demo, personal.id, 'poem', async () => ({ text: 'The waves\n\n  turn' }));
  const image = await publishWork(demo, personal.id, 'image', async (id) => {
    const shots = [await demo.media(personal.id, id, { file: screenshot(), kind: 'illustration', altText: 'Blue' }),
      await demo.media(personal.id, id, { file: movingCircle, name: 'motion.svg', type: 'image/svg+xml',
        kind: 'illustration', altText: 'A moving orange circle' })];
    return { mediaIds: shots.map((shot) => shot.id), allowDownload: true };
  });
  const track = await publishWork(demo, personal.id, 'track', async (id) => {
    const recording = await uploadTrack(demo, personal.id, id, wav(6));
    expect(recording.status, recording.errorCode ?? '').toBe('Ready');
    const cover = await demo.media(personal.id, id, { file: screenshot(), kind: 'illustration', altText: 'A cover' });
    return { audioId: recording.id, mediaIds: [cover.id], lyrics: 'La la.' };
  });
  const collection = crypto.randomUUID();
  await demo.put(`/collections/${collection}`, {
    title: 'By the sea', introduction: 'Quiet things.', visibility: 'public', revision: 0, coverId: image.id, color: '#f4a7b9',
    items: [poem, image, track].map(({ id }) => ({ id, note: 'Look.' })),
  });
  await demo.put(`/bookmarks/collections/${collection}`, {});

  const { upload } = await (await Assistant.of(demo)).tool('ayrport_save_track', { title: 'Another track', coverAltText: 'A cover' });

  const { context, page } = await signIn(browser, 'demo');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const studio = `/w/${personal.slug}`;
  await visitAll(page, [
    ['the files that a chat misses', new URL(upload!.page).pathname + new URL(upload!.page).hash],
    ['a link for files that has ended', '/send'],
    ['the poems', '/poetry'],
    ['a poem', `/poetry/${poem.id}`],
    ['a graphics post', `/graphics/${image.id}`],
    ['a track', `/music/${track.id}`],
    ['a poem in Explore', `/explore?work=${poem.id}`],
    ['a graphics post in Explore', `/explore?work=${image.id}`],
    ['a track in Explore', `/explore?work=${track.id}`],
    ['collections of each color', '/collections?mine=true'],
    ['a collection', `/collections/${collection}`],
    ['a collection to edit', `/collections/${collection}/edit`],
    ['a saved collection', '/saved'],
    ['a poem in the Studio', `${studio}/works/${poem.id}`],
    ['a graphics post in the Studio', `${studio}/works/${image.id}`],
    ['a track in the Studio', `${studio}/works/${track.id}`],
  ]);

  // The keys that move around a zoomed picture don't change it.
  await page.goto(`${APP}/graphics/${image.id}`);
  const gallery = page.getByRole('region', { name: 'Gallery' });
  await gallery.getByRole('button', { name: 'Zoom' }).click();
  await gallery.focus();
  await page.keyboard.press('ArrowRight');
  await expect(gallery.getByText('1 / 2')).toBeVisible();
  await gallery.getByRole('button', { name: 'Fit' }).click();
  await gallery.focus();
  await page.keyboard.press('ArrowRight');
  await expect(gallery.getByText('2 / 2')).toBeVisible();

  await gallery.getByRole('button', { name: 'Play animation' }).click();
  await expect(gallery.getByRole('button', { name: 'Pause animation' })).toBeVisible();
  await expect(gallery.getByRole('img', { name: 'A moving orange circle' })).toHaveJSProperty('naturalWidth', 400);

  // The player that stays below every page but the track's own, with a queue of one.
  await page.goto(`${APP}/music/${track.id}`);
  await page.getByRole('button', { name: 'Play', exact: true }).click();
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Collections' }).click();
  await expect(page).toHaveURL(/\/collections$/);
  await expect(page.getByRole('button', { name: /^Close/ })).toBeVisible();
  await expectAccessible(page, 'the music player');

  // A story: its page, and the reader with its controls shown and hidden.
  const details = { author: 'A. Writer', language: 'en', minutes: 5, credits: '', accessibility: [] };
  const { id } = await demo.post<{ id: string }>(`/workspaces/${personal.id}/games`, {
    slug: unique('a11y-read'), title: 'A story to read', description: 'Written in the page.', kind: 'story', story: details,
  });
  await page.goto(`${APP}${studio}/games/${id}/write`);
  await page.getByRole('button', { name: 'Open the example' }).click();
  await spend('upload');
  await page.getByRole('button', { name: 'Save version' }).click();
  await expect(page.getByText('Your version is saved.')).toBeVisible({ timeout: 90_000 });
  const story = await demo.game(personal.id, id);
  await demo.put(`/workspaces/${personal.id}/games/${id}`, {
    stateToken: story.stateToken, title: story.title, description: story.description, audience: 'Public', kind: 'story', story: details,
  });
  await demo.setPublished(personal.id, id, true);
  await visitAll(page, [["a story's page", `/stories/${id}`]]);
  await spend('launch', 2);
  await page.goto(`${APP}/stories/${id}/read`);
  await expect(page.frameLocator(STORY_FRAME).locator('#passage')).toBeVisible({ timeout: 30_000 });
  await expectAccessible(page, 'the reader');
  const hide = page.getByRole('button', { name: 'Hide reader controls' });
  const show = page.getByRole('button', { name: 'Show reader controls' });
  await hide.click();
  await expect(show).toBeFocused();
  await expectAccessible(page, 'the reader without its controls');
  await show.press('Enter');
  await expect(hide).toBeFocused();
  await context.close();
});
