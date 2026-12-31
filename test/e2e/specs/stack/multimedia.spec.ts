// One verified version changes from a still illustration to a playable puzzle.
import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP, ROOT } from '../../lib/env.ts';
import { publishPublic, publishingWorkspace, unique } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { gameFrame, gameFrameOf } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';
import { zip } from '../../lib/zip.ts';

async function guideFerry(page: Page, gameId: string, mode: 'preview' | 'public') {
  await spend('launch', 2);
  await page.goto(`${APP}/artifacts/${gameId}/open${mode === 'preview' ? '?preview=true' : ''}`);
  const frame = gameFrame(page);
  const press = (name: string) => {
    const button = frame.getByRole('button', { name, exact: true });
    return mode === 'preview' ? button.click() : button.tap();
  };
  const title = frame.getByRole('heading', { name: 'The last ferry' });
  await expect(title).toBeVisible({ timeout: 30_000 });
  const origin = new URL(gameFrameOf(page).url()).origin;
  expect(origin).not.toBe(new URL(APP).origin);
  for (const method of ['GET', 'HEAD']) {
    const type = await title.evaluate(async (_, method) =>
      (await fetch('/cues.vtt', { method })).headers.get('Content-Type'), method);
    expect(type).toMatch(/^text\/vtt/);
  }
  await press('Sound off');
  await expect(frame.getByRole('button', { name: 'Sound on', pressed: true })).toBeVisible();
  await press('Sound on');
  await press('Read the log');
  const clue = frame.getByText(/Two long flashes/);
  await expect(clue).toBeVisible();
  await press('View illustration');
  await expect(clue).toBeHidden();
  await expect(frame.getByRole('img', { name: /lighthouse/ })).toBeVisible();
  await press('Back to story');
  await expect(clue).toBeVisible();
  await press('Take the watch');
  await press('Send signal');
  await expect(frame.getByRole('status')).toContainText('The ferry waits');
  await press('Flash 1, Short');
  await press('Flash 3, Short');
  await press('Send signal');
  await expect(frame.getByRole('heading', { name: 'Safe home' })).toBeVisible();
  await press('Start again');
  await expect(title).toBeVisible();
  return origin;
}

test('The Last Ferry works in a private desktop preview and a public phone player', async ({ browser }) => {
  const publisher = new Api('publisher');
  const bytes = zip(['ayrport-game.json', 'index.html', 'main.js'].map(name => ({
    name, data: readFileSync(`${ROOT}examples/artifacts/the-last-ferry/${name}`),
  })).concat([{ name: 'cues.vtt', data: Buffer.from('WEBVTT\n\n00:00.000 --> 00:02.000\nFog') }]));
  const workspace = await publishingWorkspace(publisher);
  const title = await publisher.createGame(workspace, unique('last-ferry'), 'The last ferry');
  const upload = await publisher.upload(workspace, title.id, bytes, { 'Ayrport-Release-Schema': '3' });
  expect(upload.status, upload.errorCode ?? 'ready').toBe('Ready');
  expect((await publisher.game(workspace, title.id)).activeReleaseId).toBeNull();
  expect(await publisher.releases(workspace, title.id)).toMatchObject([{
    id: upload.releaseId,
    artifact: { action: 'explore', categories: ['story', 'puzzle', 'illustration'] },
  }]);
  await publisher.activate(workspace, title.id, upload.releaseId!);
  const game = await publisher.game(workspace, title.id);
  expect(game.activeReleaseId).toBe(upload.releaseId);
  expect((await new Api().details(game.id)).status).toBe(404);
  const desktop = await signIn(browser, 'publisher');
  const preview = await guideFerry(desktop.page, game.id, 'preview');
  await desktop.context.close();

  await publishPublic(publisher, game);
  const phone = await browser.newContext({ viewport: { width: 390, height: 844 }, hasTouch: true });
  const live = await guideFerry(await phone.newPage(), game.id, 'public');
  expect(live).not.toBe(preview);
  await phone.close();
});
