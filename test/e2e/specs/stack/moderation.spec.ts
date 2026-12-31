// Moderation (docs/workspaces.md, "Moderation"): a player reports a work, which goes to the moderators in Accounts. When
// they hide it nobody but an operator can play it, sessions already open included. Shown again, it is as its publisher
// left it.
import { expect, test } from '@playwright/test';
import { decide, reports, subjectOf } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { workFile, openSession } from '../../lib/delivery.ts';
import { ACCOUNTS, APP } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { GONE, expectUnplayable, play, serviceAction } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
let work: StudioWork;
let workspaceSlug = '';

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  work = await publishPublic(publisher, await readyWork(publisher, workspaceId, 'moderation'));
});

test('a player signs in to report a game from its page, and the report reaches Accounts', async ({ browser }) => {
  const guest = await visitor(browser, `/artifacts/${work.id}`);
  await guest.page.getByTestId('report').click();
  await guest.page.getByRole('dialog', { name: 'Report this artifact' }).getByRole('button', { name: 'Sign in to report' }).click();
  await guest.page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  await guest.context.close();
  expect((await anonymous.call('POST', '/reports', { kind: 'title', id: work.id, category: 'malware' })).status).toBe(401);

  const { context, page } = await signIn(browser, 'player', { path: `/artifacts/${work.id}` });
  await page.getByTestId('report').click();
  const dialog = page.getByRole('dialog', { name: 'Report this artifact' });
  await dialog.getByLabel('Malware or a harmful link').check();
  await dialog.getByLabel('Anything to add?').fill('It tries to open popups.');
  await dialog.getByRole('button', { name: 'Send report' }).click();
  await expect(page.getByText('Thanks. A moderator will look at it.')).toBeVisible();
  await expect(dialog).toHaveCount(0);
  await context.close();

  const sent = (await reports()).filter((report) => report.item.id === work.id);
  expect(sent).toEqual([
    expect.objectContaining({
      reporter: await subjectOf('player'),
      category: 'malware',
      reason: 'It tries to open popups.',
      item: expect.objectContaining({ kind: 'title', url: `${APP}/u/${workspaceSlug}/${work.slug}` }),
    }),
  ]);
});

test('once a moderator hides the game nobody plays it, open sessions included, and only an operator can open it', async ({ browser }) => {
  const open = await openSession(anonymous, work.id);
  expect((await workFile(open.host, '/index.html', { cookie: open.cookie })).status).toBe(200);
  const playing = await signIn(browser, 'player');
  const frame = await play(playing.page, work.id);
  expect(await serviceAction(frame, '#leaderboard')).toBe('Done.');

  await decide(work.id, true);
  await expect.poll(async () => (await player.details(work.id)).status, { timeout: 45_000, intervals: [1000] }).toBe(404);

  // From then on: the open session's next file, the running work's next service call, a new launch, the catalog and
  // the publisher's attempt to publish again.
  expect((await workFile(open.host, '/index.html', { cookie: open.cookie })).status).toBe(404);
  expect((await workFile(open.host, '/game.js', { cookie: open.cookie, method: 'HEAD' })).status).toBe(404);
  expect(await serviceAction(frame, '#leaderboard')).toMatch(GONE);
  expect((await anonymous.launch(work.id)).status).toBe(404);
  expect((await anonymous.catalog()).map((g) => g.id)).not.toContain(work.id);
  const republish = await publisher.call<{ code: string }>('PUT', `/workspaces/${work.workspaceId}/works/${work.id}/publication`, { published: true, stateToken: (await publisher.work(work.workspaceId, work.id)).stateToken });
  expect([republish.status, republish.json.code]).toEqual([409, 'title-hidden']);
  // Its editors can't preview it either.
  expect((await publisher.launch(work.id, { test: true })).status).toBe(404);
  await expectUnplayable(playing.page, work.id);
  await playing.context.close();

  const studio = await signIn(browser, 'publisher', { path: `/w/${workspaceSlug}/works/${work.id}` });
  await expect(studio.page.getByTestId('hidden-notice')).toContainText('Hidden by a moderator.');
  await expect(studio.page.getByRole('link', { name: 'See the decision or appeal' })).toHaveAttribute('href', new RegExp(`^${ACCOUNTS}/`));
  await expect(studio.page.getByTestId('title-status')).toHaveText('Hidden');
  await studio.context.close();

  const operator = await signIn(browser, 'demo');
  await play(operator.page, work.id);
  await operator.context.close();
});

test('shown again, the game is back as its publisher left it', async ({ browser }) => {
  await decide(work.id, false);
  await expect.poll(async () => (await anonymous.details(work.id)).status, { timeout: 45_000, intervals: [1000] }).toBe(200);
  const studioWork = await publisher.work(work.workspaceId, work.id);
  expect([studioWork.isHidden, studioWork.isPublished]).toEqual([false, true]);
  expect((await anonymous.catalog()).map((g) => g.id)).toContain(work.id);
  const guest = await visitor(browser);
  await play(guest.page, work.id);
  await guest.context.close();
});
