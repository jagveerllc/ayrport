// axe on every page a person reaches, as someone who publishes, so every page has content:
// WCAG 2.2 A and AA and axe's best practices. Serious and critical violations fail, and so do headings that skip a
// level; the work’s own document (its frame, another origin the publisher controls) is left out.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { personalWorkspace } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { Assistant } from '../../lib/assistant.ts';
import { APP } from '../../lib/env.ts';
import { publishPublic, readyGame, unique } from '../../lib/games.ts';
import { GAME_FRAME, play } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const demo = new Api('demo');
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
      .withTags(TAGS).exclude(GAME_FRAME).analyze();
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

test('the universal workspace and private assistant pass axe in both themes', async ({ browser }) => {
  const personal = await personalWorkspace(demo);
  const editor = await Assistant.of(demo, ['ayrport.read', 'ayrport.write', 'ayrport.project']);
  const { titleId } = await editor.tool<{ titleId: string }>('ayrport_create_project', {
    title: unique('a11y-poem'), requestId: crypto.randomUUID(),
    project: { kit: 'artifact-v1', recipe: 'static-v1', files: [{ path: 'index.html', text: '<h1>Waves</h1>' }] },
  });
  const { upload } = await editor.tool('ayrport_save_artifact', { titleId });
  const { context, page } = await signIn(browser, 'demo');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await visitAll(page, [
    ['the files a chat needs', new URL(upload!.page).pathname + new URL(upload!.page).hash],
    ['a link for files that has ended', '/send'],
    ['the multimedia editor', `/w/${personal.slug}/games/${titleId}/edit`],
  ]);
  for (const name of ['Assistant', 'History', 'Examples', 'Files & code']) {
    await page.getByRole('button', { name, exact: true }).click();
    await expectAccessible(page, name);
    await expectFitsBetweenWidths(page, name);
  }
  await context.close();
});
