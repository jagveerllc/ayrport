// Cloud saves (docs/contracts.md, "Work host and bridge"): the work saves and loads through the format's SDK and the
// app, a write from an older revision conflicts, and My saves lists the player's saves by work, exports all
// of them or one work's, and deletes a slot or a work's saves, also after the work has gone offline.
import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { Api, type StudioWork } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { catchRocket, play, serviceStatus } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const friend = new Api('friend');
let work: StudioWork;

type Save = { slot: string; data: { caught: number; total: number }; revision: number };
type MySave = { workId: string; workTitle: string; slot: string; revision: number };

/** The save as the game would read it. */
const saved = async (person: Api) => (await person.service<Save | null>(work.id, 'saves.load', { slot: 'main' })).json.result;

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  work = await publishPublic(publisher, await readyWork(publisher, workspaceId, 'saves'));
});

test('the game goes on where it was, and two windows that both save lose nothing', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'player');
  const first = await play(page, work.id);
  await catchRocket(first, 3);
  await expect.poll(async () => (await saved(player))?.data).toEqual({ caught: 3, total: 3 });

  // A second window starts from the save. The first one saves again; what the second one sends then is from before that.
  const secondPage = await context.newPage();
  const second = await play(secondPage, work.id);
  const score = second.locator('#score');
  await expect(score).toHaveText('Caught: 3 / 10');
  await catchRocket(first, 2, 5);
  await expect.poll(async () => (await saved(player))?.data.total).toBe(5);
  await second.locator('#rocket').click();
  await expect(serviceStatus(second)).toHaveText('You also play in another window. This one goes on from there.');
  await expect(score).toHaveText('Caught: 5 / 10');
  await catchRocket(second, 1, 6);
  await expect.poll(async () => (await saved(player))?.data).toEqual({ caught: 6, total: 6 });

  // Saves belong to the player: another person has none for this work.
  expect(await saved(friend)).toBeNull();
  await context.close();
});

test('My saves groups the game’s slots, downloads all and one game’s saves as JSON, and deletes a slot then the rest', async ({ browser }) => {
  // A second slot, so the work holds two.
  expect((await player.service(work.id, 'saves.save', { slot: 'spare', data: { total: 1 }, revision: null })).status).toBe(200);
  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: work.title }) });
  await expect(card).toContainText('Slot main');
  await expect(card).toContainText('Slot spare');

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download all saves' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toBe('ayrport-saves.json');
  const exported = JSON.parse(readFileSync((await file.path())!, 'utf8')) as { exportedAt: string; saves: { workId: string; workTitle: string; slot: string; data: unknown }[] };
  expect(exported.saves).toContainEqual(expect.objectContaining({ workId: work.id, workTitle: work.title, slot: 'main', data: { caught: 6, total: 6 } }));

  const one = page.waitForEvent('download');
  await card.getByRole('button', { name: `Download saves for ${work.title}` }).click();
  const oneFile = await one;
  expect(oneFile.suggestedFilename()).toBe(`ayrport-saves-${work.id.replace(/-/g, '')}.json`);
  const oneWork = JSON.parse(readFileSync((await oneFile.path())!, 'utf8')) as { saves: { workId: string; slot: string }[] };
  expect(oneWork.saves.map((s) => [s.workId, s.slot])).toEqual([
    [work.id, 'main'],
    [work.id, 'spare'],
  ]);

  await card.getByRole('button', { name: 'Delete slot main' }).click();
  await page.getByRole('button', { name: 'Delete save', exact: true }).click();
  await expect(card).not.toContainText('Slot main');
  await expect(card).toContainText('Slot spare');
  expect(await saved(player)).toBeNull();

  await card.getByRole('button', { name: `Delete all saves for ${work.title}` }).click();
  await expect(page.getByRole('alertdialog')).toContainText('They will be deleted permanently.');
  await page.getByRole('button', { name: 'Delete saves', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.mySaves()).filter((s) => s.workId === work.id)).toEqual([]);
  await context.close();
});

test('a save stays listable, exportable and deletable after its game goes offline', async ({ browser }) => {
  const created = await player.service<Save>(work.id, 'saves.save', { slot: 'offline', data: { total: 7 }, revision: null });
  expect(created.status).toBe(200);
  const { revision } = created.json.result;
  await publisher.setPublished(work.workspaceId, work.id, false);

  // The work is gone for the player, writes through it too...
  expect((await player.details(work.id)).status).toBe(404);
  expect((await player.service(work.id, 'saves.list')).status).toBe(404);
  const write = await player.service(work.id, 'saves.save', { slot: 'offline', data: { total: 8 }, revision });
  expect([write.status, write.json.code]).toEqual([404, 'unavailable']);
  // ...but the save is still the player's.
  expect((await player.get<MySave[]>('/me/saves')).find((s) => s.workId === work.id)).toMatchObject({ slot: 'offline', revision });
  expect((await player.get<Save>(`/me/saves/${work.id}/offline`)).data).toEqual({ total: 7 });
  const exported = await player.call<{ saves: { workId: string; slot: string }[] }>('GET', '/me/saves/export');
  expect(exported.headers.get('content-disposition')).toBe('attachment; filename=ayrport-saves.json');
  expect(exported.json.saves).toContainEqual(expect.objectContaining({ workId: work.id, slot: 'offline' }));
  const stale = await player.call('DELETE', `/me/saves/${work.id}/offline?revision=${revision + 1}`);
  expect(stale.status).toBe(409);

  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: work.title }) });
  await expect(card).toContainText('Slot offline');
  await card.getByRole('button', { name: 'Delete slot offline' }).click();
  await page.getByRole('button', { name: 'Delete save', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.get<MySave[]>('/me/saves')).filter((s) => s.workId === work.id)).toEqual([]);
  await context.close();
});
