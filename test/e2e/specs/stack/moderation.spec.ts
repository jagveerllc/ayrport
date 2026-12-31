// Moderation (docs/workspaces.md, "Moderation"): a player reports a game, which goes to the moderators in Accounts. When
// they hide it nobody but an operator can play it, sessions already open included. Shown again, it is as its publisher
// left it.
import { expect, test } from '@playwright/test';
import { decide, reports, subjectOf } from '../../lib/accounts.ts';
import { Api, type StudioGame } from '../../lib/api.ts';
import { gameFile, openSession } from '../../lib/delivery.ts';
import { ACCOUNTS, APP } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, readyGame } from '../../lib/games.ts';
import { expectUnplayable, play, serviceAction } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
let game: StudioGame;
let workspaceSlug = '';

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  game = await publishPublic(publisher, await readyGame(publisher, workspaceId, 'moderation'));
});

test('a player signs in to report a game from its page, and the report reaches Accounts', async ({ browser }) => {
  const guest = await visitor(browser, `/artifacts/${game.id}`);
  await guest.page.getByTestId('report').click();
  await guest.page.getByRole('dialog', { name: 'Report this artifact' }).getByRole('button', { name: 'Sign in to report' }).click();
  await guest.page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  await guest.context.close();
  expect((await anonymous.call('POST', '/reports', { kind: 'title', id: game.id, category: 'malware' })).status).toBe(401);

  const { context, page } = await signIn(browser, 'player', { path: `/artifacts/${game.id}` });
  await page.getByTestId('report').click();
  const dialog = page.getByRole('dialog', { name: 'Report this artifact' });
  await dialog.getByLabel('Malware or a harmful link').check();
  await dialog.getByLabel('Anything to add?').fill('It tries to open popups.');
  await dialog.getByRole('button', { name: 'Send report' }).click();
  await expect(page.getByText('Thanks. A moderator will look at it.')).toBeVisible();
  await expect(dialog).toHaveCount(0);
  await context.close();

  const sent = (await reports()).filter((report) => report.item.id === game.id);
  expect(sent).toEqual([
    expect.objectContaining({
      reporter: await subjectOf('player'),
      category: 'malware',
      reason: 'It tries to open popups.',
      item: expect.objectContaining({ kind: 'title', url: `${APP}/artifacts/${game.id}` }),
    }),
  ]);
});

test('once a moderator hides the game nobody plays it, open sessions included, and only an operator can open it', async ({ browser }) => {
  const open = await openSession(anonymous, game.id);
  expect((await gameFile(open.host, '/index.html', { cookie: open.cookie })).status).toBe(200);
  const playing = await signIn(browser, 'player');
  const frame = await play(playing.page, game.id);
  expect(await serviceAction(frame, '#leaderboard')).toBe('Ready.');

  await decide(game.id, true);
  await expect.poll(async () => (await player.details(game.id)).status, { timeout: 45_000, intervals: [1000] }).toBe(404);

  // From then on: the open session's next file, the running game's next service call, a new launch, the catalog and
  // the publisher's attempt to publish again.
  expect((await gameFile(open.host, '/index.html', { cookie: open.cookie })).status).toBe(404);
  expect((await gameFile(open.host, '/game.mjs', { cookie: open.cookie, method: 'HEAD' })).status).toBe(404);
  expect(await serviceAction(frame, '#leaderboard')).toBe('not-found: Game unavailable.');
  expect((await anonymous.launch(game.id)).status).toBe(404);
  expect((await anonymous.catalog()).map((g) => g.id)).not.toContain(game.id);
  const republish = await publisher.call<{ code: string }>('PUT', `/workspaces/${game.workspaceId}/games/${game.id}/publication`, { published: true });
  expect([republish.status, republish.json.code]).toEqual([409, 'title-hidden']);
  // Its editors can't preview it either.
  expect((await publisher.launch(game.id, true)).status).toBe(404);
  await expectUnplayable(playing.page, game.id);
  await playing.context.close();

  const studio = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/games/${game.id}` });
  await expect(studio.page.getByTestId('hidden-notice')).toContainText('Hidden by a moderator.');
  await expect(studio.page.getByRole('link', { name: 'See the decision or appeal' })).toHaveAttribute('href', new RegExp(`^${ACCOUNTS}/`));
  await expect(studio.page.getByTestId('title-status')).toHaveText('Hidden');
  await studio.context.close();

  const operator = await signIn(browser, 'demo');
  await play(operator.page, game.id);
  await operator.context.close();
});

test('shown again, the game is back as its publisher left it', async ({ browser }) => {
  await decide(game.id, false);
  await expect.poll(async () => (await anonymous.details(game.id)).status, { timeout: 45_000, intervals: [1000] }).toBe(200);
  const studioGame = await publisher.game(game.workspaceId, game.id);
  expect([studioGame.isHidden, studioGame.isPublished]).toEqual([false, true]);
  expect((await anonymous.catalog()).map((g) => g.id)).toContain(game.id);
  const guest = await visitor(browser);
  await play(guest.page, game.id);
  await guest.context.close();
});
