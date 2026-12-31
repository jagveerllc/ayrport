// What people choose for Explore (docs/playing.md, "Choose what Explore shows"): the settings page, the feed that comes from the
// server, and the notice of a title with mature themes, which has to let the challenge itself start too.
import { expect, test, type Page } from '@playwright/test';
import { person, personalWorkspace } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { APP, RUN } from '../../lib/env.ts';
import { challengeZip, publishPublic, readyGame } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { signIn } from '../../lib/session.ts';
import { publishPoem } from '../../lib/works.ts';

const maker = new Api(`feed-maker-${RUN}`);
const fan = `feed-fan-${RUN}`;

/** Turns the switch and waits until the server has the choice. */
async function turn(page: Page, name: string): Promise<void> {
  const saved = page.waitForResponse((r) => r.url().includes('/api/settings') && r.request().method() !== 'GET' && r.ok());
  await page.getByRole('switch', { name }).click();
  await saved;
}

/** Opens Explore and waits until the server knows that its first card was seen. */
async function open(page: Page): Promise<void> {
  const seen = page.waitForResponse((r) => r.url().includes('/api/explore/seen/') && r.status() === 204);
  await page.goto(`${APP}/explore`);
  await seen;
}

test('the feed has only creators whom the person follows, nothing twice, and mature themes on request', async ({ browser }) => {
  const { id } = await personalWorkspace(maker);
  const poem = await publishPoem(maker, id, 'feed-poem');
  const game = await publishPublic(maker, await readyGame(maker, id, 'feed-game', challengeZip()));
  const gamelets = `/workspaces/${id}/games/${game.id}/gamelets`;
  const draft = await maker.post<{ id: string; stateToken: string; revisions: { id: string }[] }>(gamelets,
    { entry: 'project', slug: 'quick-catch', releaseId: game.activeReleaseId });
  await maker.put(`${gamelets}/${draft.id}/publication`, { stateToken: draft.stateToken, revisionId: draft.revisions[0]!.id });
  await maker.updateGame(id, game.id, { suitability: 'mature', contentNotes: 'Rockets are lost.' });

  await person(fan);
  const { context, page } = await signIn(browser, fan, { path: `/u/${maker.username}` });
  await page.getByRole('button', { name: 'Follow', exact: true }).click();
  await expect(page.getByRole('button', { name: '1 follower' })).toBeVisible();
  await page.goto(`${APP}/settings/explore`);
  await turn(page, 'Only creators you follow');
  await turn(page, 'What you’ve already seen');

  const next = page.getByTestId('explore-next');
  const nothing = page.getByRole('heading', { name: 'Nothing new from the creators you follow' });
  await open(page);
  await expect(page.getByRole('heading', { name: poem.title })).toBeVisible();
  await next.click();
  await expect(nothing).toBeVisible();

  await page.getByRole('link', { name: 'Change what Explore shows' }).click();
  await turn(page, 'Mature themes');
  await page.goto(`${APP}/explore`);
  await expect(page.getByText('Rockets are lost.')).toBeVisible();
  await expect(page.getByRole('heading', { name: game.title })).toBeVisible();
  // The launch and its redemption.
  await spend('launch', 2);
  const seen = page.waitForResponse((r) => r.url().includes('/api/explore/seen/') && r.status() === 204);
  await page.getByRole('button', { name: 'Show this artifact' }).click();
  await expect(page.getByRole('heading', { name: 'Quick Catch' })).toBeVisible();
  // The challenge is told which round it is and to start. Its files but the page come from the game itself.
  const challenge = page.locator('app-gamelet-frame iframe').contentFrame();
  await expect(challenge.getByText('Launches: 0 / 3')).toBeVisible({ timeout: 30_000 });
  await seen;
  const won = page.waitForResponse((r) => r.url().endsWith('/complete') && r.ok());
  for (let caught = 0; caught < 3; caught += 1) await challenge.locator('#rocket').click();
  expect(await (await won).json()).toMatchObject({ completed: true, firstWin: true });

  await page.goto(`${APP}/explore`);
  await expect(nothing).toBeVisible();
  await page.getByRole('button', { name: 'Start over' }).click();
  await expect(next).toBeVisible();
  await expect(nothing).toHaveCount(0);
  await context.close();
});
