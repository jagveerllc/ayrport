// Cloud saves (docs/contracts.md, "Game host and bridge"): the game saves and loads through the SDK and the app's
// bridge, concurrent writes from a stale revision conflict, and My saves lists the player's saves by game, exports all
// of them or one game's, and deletes a slot or a game's saves, also after the game has gone offline.
import { readFileSync } from 'node:fs';
import { expect, test, type FrameLocator } from '@playwright/test';
import { Api, type StudioGame } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyGame } from '../../lib/games.ts';
import { catchRocket, play, serviceAction, serviceStatus } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const friend = new Api('friend');
let game: StudioGame;

type Save = { data: { launches: number }; revision: string };
type MySave = { gameId: string; gameTitle: string; slot: string; revision: string };

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  game = await publishPublic(publisher, await readyGame(publisher, workspaceId, 'saves'));
});

const score = (frame: FrameLocator) => frame.locator('#score');

test('the game saves and loads through the bridge, and a write from a stale revision conflicts', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'player');
  const first = await play(page, game.id);
  await expect(serviceStatus(first)).toContainText('Ayrport connected.');
  await catchRocket(first, 3);
  expect(await serviceAction(first, '#save')).toBe('Ready.');
  const saved = await player.get<Save>(`/games/${game.id}/saves/main`);
  expect(saved.data).toEqual({ launches: 3 });

  await first.locator('#restart').click();
  await expect(score(first)).toHaveText('Launches: 0 / 10');
  expect(await serviceAction(first, '#load')).toBe('Ready.');
  await expect(score(first)).toHaveText('Launches: 3 / 10');

  // A second tab loads the same revision. The first saves again; the second's save, from the old revision, conflicts.
  const secondPage = await context.newPage();
  const second = await play(secondPage, game.id);
  expect(await serviceAction(second, '#load')).toBe('Ready.');
  await expect(score(second)).toHaveText('Launches: 3 / 10');
  await first.locator('#rocket').click();
  expect(await serviceAction(first, '#save')).toBe('Ready.');
  await second.locator('#rocket').click();
  await second.locator('#rocket').click();
  expect(await serviceAction(second, '#save')).toBe('conflict: The save changed on another device.');
  expect((await player.get<Save>(`/games/${game.id}/saves/main`)).data).toEqual({ launches: 4 });

  // After loading the newer revision, the second tab saves over it.
  expect(await serviceAction(second, '#load')).toBe('Ready.');
  await expect(score(second)).toHaveText('Launches: 4 / 10');
  await second.locator('#rocket').click();
  expect(await serviceAction(second, '#save')).toBe('Ready.');
  expect((await player.get<Save>(`/games/${game.id}/saves/main`)).data).toEqual({ launches: 5 });

  // Saves belong to the player: another person has none for this game.
  expect(await friend.get<unknown[]>(`/games/${game.id}/saves`)).toEqual([]);
  await context.close();
});

test('My saves groups the game’s slots, downloads all and one game’s saves as JSON, and deletes a slot then the rest', async ({ browser }) => {
  // A second slot, so the game holds two.
  expect((await player.call('PUT', `/games/${game.id}/saves/spare`, { data: { launches: 1 } }, { 'If-None-Match': '*' })).status).toBe(200);
  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: game.title }) });
  await expect(card).toContainText('Slot main');
  await expect(card).toContainText('Slot spare');

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download all saves' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toBe('ayrport-saves.json');
  const exported = JSON.parse(readFileSync((await file.path())!, 'utf8')) as { exportedAt: string; saves: { gameId: string; gameTitle: string; slot: string; data: unknown }[] };
  expect(exported.saves).toContainEqual(expect.objectContaining({ gameId: game.id, gameTitle: game.title, slot: 'main', data: { launches: 5 } }));

  const one = page.waitForEvent('download');
  await card.getByRole('button', { name: `Download saves for ${game.title}` }).click();
  const oneFile = await one;
  expect(oneFile.suggestedFilename()).toBe(`ayrport-saves-${game.id.replace(/-/g, '')}.json`);
  const oneGame = JSON.parse(readFileSync((await oneFile.path())!, 'utf8')) as { saves: { gameId: string; slot: string }[] };
  expect(oneGame.saves.map((s) => [s.gameId, s.slot])).toEqual([
    [game.id, 'main'],
    [game.id, 'spare'],
  ]);

  await card.getByRole('button', { name: 'Delete slot main' }).click();
  await page.getByRole('button', { name: 'Delete save', exact: true }).click();
  await expect(card).not.toContainText('Slot main');
  await expect(card).toContainText('Slot spare');
  expect((await player.call('GET', `/games/${game.id}/saves/main`)).status).toBe(404);

  await card.getByRole('button', { name: `Delete all saves for ${game.title}` }).click();
  await expect(page.getByRole('alertdialog')).toContainText('They will be deleted permanently.');
  await page.getByRole('button', { name: 'Delete saves', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.mySaves()).filter((s) => s.gameId === game.id)).toEqual([]);
  await context.close();
});

test('a save stays listable, exportable and deletable after its game goes offline', async ({ browser }) => {
  const created = await player.call<{ revision: string }>('PUT', `/games/${game.id}/saves/offline`, { data: { launches: 7 } }, { 'If-None-Match': '*' });
  expect(created.status).toBe(200);
  await publisher.setPublished(game.workspaceId, game.id, false);

  // The game is gone for the player, writes through it too...
  expect((await player.details(game.id)).status).toBe(404);
  expect((await player.call('GET', `/games/${game.id}/saves`)).status).toBe(404);
  const write = await player.call('PUT', `/games/${game.id}/saves/offline`, { data: { launches: 8 } }, { 'If-Match': created.json.revision });
  expect(write.status).toBe(404);
  // ...but the save is still the player's.
  expect((await player.get<MySave[]>('/me/saves')).find((s) => s.gameId === game.id)).toMatchObject({ slot: 'offline', revision: created.json.revision });
  expect((await player.get<Save>(`/me/saves/${game.id}/offline`)).data).toEqual({ launches: 7 });
  const exported = await player.call<{ saves: { gameId: string; slot: string }[] }>('GET', '/me/saves/export');
  expect(exported.headers.get('content-disposition')).toBe('attachment; filename=ayrport-saves.json');
  expect(exported.json.saves).toContainEqual(expect.objectContaining({ gameId: game.id, slot: 'offline' }));
  const stale = await player.call('DELETE', `/me/saves/${game.id}/offline`, undefined, { 'If-Match': '"00000000000000000000000000000000"' });
  expect(stale.status).toBe(412);

  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: game.title }) });
  await expect(card).toContainText('Slot offline');
  await card.getByRole('button', { name: 'Delete slot offline' }).click();
  await page.getByRole('button', { name: 'Delete save', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.get<MySave[]>('/me/saves')).filter((s) => s.gameId === game.id)).toEqual([]);
  await context.close();
});
