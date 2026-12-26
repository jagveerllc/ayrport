// A creator's statistics (docs/contracts.md, "Plays"): a player opens a game from its card on another site, plays, and
// leaves. Its studio says where they came from, how long they played, on what, and where a script failed.
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, readyGame } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { gameFrame } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

interface Stats {
  plays: number;
  playTime: { plays: number; medianSeconds: number } | null;
  sources: { name: string | null; plays: number }[];
  devices: { name: string | null; plays: number }[];
  errors: { type: string; file: string; line: number; column: number; plays: number }[];
}

const publisher = new Api('publisher');

test('a play from the card on another site reaches the studio, with its time and its script error', async ({ browser }) => {
  const game = await publishPublic(publisher, await readyGame(publisher, await publishingWorkspace(publisher), 'statistics'));
  const { context, page } = await visitor(browser);
  await page.goto(`${APP}/api/pages/titles/${game.id}/card`);
  const [title] = await Promise.all([context.waitForEvent('page'), page.getByRole('link').click()]);
  await expect(title.getByRole('heading', { name: game.title, level: 1 })).toBeVisible();
  await spend('launch', 2);
  await title.getByRole('link', { name: 'Play', exact: true }).click();
  const frame = gameFrame(title);
  await expect(frame.locator('#rocket')).toBeVisible({ timeout: 30_000 });
  await frame.locator('body').evaluate((body) => {
    const view = body.ownerDocument.defaultView!;
    view.dispatchEvent(new ErrorEvent('error', {
      error: new TypeError('what the player typed'), filename: `${view.location.origin}/game.mjs`, lineno: 12, colno: 4,
    }));
  });
  await title.waitForTimeout(1500);
  await title.goto(`${APP}/games`);

  const stats = () => publisher.get<Stats>(`/workspaces/${game.workspaceId}/games/${game.id}/stats`);
  await expect.poll(async () => (await stats()).errors, { timeout: 15_000 }).toEqual([
    expect.objectContaining({ type: 'TypeError', file: 'game.mjs', line: 12, column: 4, plays: 1 }),
  ]);
  const { plays, playTime, sources, devices } = await stats();
  expect([plays, sources, devices]).toEqual([1, [{ name: 'embed', plays: 1 }], [{ name: 'computer', plays: 1 }]]);
  expect(playTime!.medianSeconds).toBeGreaterThanOrEqual(1);
  await context.close();

  const studio = await signIn(browser, 'publisher', { path: `/w/${(await publisher.personal()).slug}/games/${game.id}` });
  await studio.page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(studio.page.getByTestId('plays-sources')).toContainText('Your card on another site');
  await expect(studio.page.getByTestId('plays-errors')).toContainText('TypeError in game.mjs:12:4');
  await expect(studio.page.locator('body')).not.toContainText('what the player typed');
  await studio.context.close();
});
