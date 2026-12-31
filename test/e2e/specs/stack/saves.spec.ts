// Cloud saves (docs/contracts.md, "Work host and bridge"): the work saves and loads through the SDK and the app's
// bridge, concurrent writes from a stale revision conflict, and My saves lists the player's saves by work, exports all
// of them or one work's, and deletes a slot or a work's saves, also after the work has gone offline.
import { readFileSync } from 'node:fs';
import { expect, test, type FrameLocator } from '@playwright/test';
import { Api, type StudioWork } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { catchRocket, play, serviceAction, serviceStatus } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const friend = new Api('friend');
let work: StudioWork;

type Save = { data: { launches: number }; revision: string };
type MySave = { workId: string; workTitle: string; slot: string; revision: string };

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  work = await publishPublic(publisher, await readyWork(publisher, workspaceId, 'saves'));
});

const score = (frame: FrameLocator) => frame.locator('#score');

test('the game saves and loads through the bridge, and a write from a stale revision conflicts', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'player');
  const first = await play(page, work.id);
  await expect(serviceStatus(first)).toContainText('Ayrport connected.');
  await catchRocket(first, 3);
  expect(await serviceAction(first, '#save')).toBe('Ready.');
  const saved = await player.get<Save>(`/works/${work.id}/saves/main`);
  expect(saved.data).toEqual({ launches: 3 });

  await first.locator('#restart').click();
  await expect(score(first)).toHaveText('Launches: 0 / 10');
  expect(await serviceAction(first, '#load')).toBe('Ready.');
  await expect(score(first)).toHaveText('Launches: 3 / 10');

  // A second tab loads the same revision. The first saves again; the second's save, from the old revision, conflicts.
  const secondPage = await context.newPage();
  const second = await play(secondPage, work.id);
  expect(await serviceAction(second, '#load')).toBe('Ready.');
  await expect(score(second)).toHaveText('Launches: 3 / 10');
  await first.locator('#rocket').click();
  expect(await serviceAction(first, '#save')).toBe('Ready.');
  await second.locator('#rocket').click();
  await second.locator('#rocket').click();
  expect(await serviceAction(second, '#save')).toBe('conflict: The save changed on another device.');
  expect((await player.get<Save>(`/works/${work.id}/saves/main`)).data).toEqual({ launches: 4 });

  // After loading the newer revision, the second tab saves over it.
  expect(await serviceAction(second, '#load')).toBe('Ready.');
  await expect(score(second)).toHaveText('Launches: 4 / 10');
  await second.locator('#rocket').click();
  expect(await serviceAction(second, '#save')).toBe('Ready.');
  expect((await player.get<Save>(`/works/${work.id}/saves/main`)).data).toEqual({ launches: 5 });

  // Saves belong to the player: another person has none for this work.
  expect(await friend.get<unknown[]>(`/works/${work.id}/saves`)).toEqual([]);
  await context.close();
});

test('My saves groups the game’s slots, downloads all and one game’s saves as JSON, and deletes a slot then the rest', async ({ browser }) => {
  // A second slot, so the work holds two.
  expect((await player.call('PUT', `/works/${work.id}/saves/spare`, { data: { launches: 1 } }, { 'If-None-Match': '*' })).status).toBe(200);
  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: work.title }) });
  await expect(card).toContainText('Slot main');
  await expect(card).toContainText('Slot spare');

  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download all saves' }).click();
  const file = await download;
  expect(file.suggestedFilename()).toBe('ayrport-saves.json');
  const exported = JSON.parse(readFileSync((await file.path())!, 'utf8')) as { exportedAt: string; saves: { workId: string; workTitle: string; slot: string; data: unknown }[] };
  expect(exported.saves).toContainEqual(expect.objectContaining({ workId: work.id, workTitle: work.title, slot: 'main', data: { launches: 5 } }));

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
  expect((await player.call('GET', `/works/${work.id}/saves/main`)).status).toBe(404);

  await card.getByRole('button', { name: `Delete all saves for ${work.title}` }).click();
  await expect(page.getByRole('alertdialog')).toContainText('They will be deleted permanently.');
  await page.getByRole('button', { name: 'Delete saves', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.mySaves()).filter((s) => s.workId === work.id)).toEqual([]);
  await context.close();
});

test('a save stays listable, exportable and deletable after its game goes offline', async ({ browser }) => {
  const created = await player.call<{ revision: string }>('PUT', `/works/${work.id}/saves/offline`, { data: { launches: 7 } }, { 'If-None-Match': '*' });
  expect(created.status).toBe(200);
  await publisher.setPublished(work.workspaceId, work.id, false);

  // The work is gone for the player, writes through it too...
  expect((await player.details(work.id)).status).toBe(404);
  expect((await player.call('GET', `/works/${work.id}/saves`)).status).toBe(404);
  const write = await player.call('PUT', `/works/${work.id}/saves/offline`, { data: { launches: 8 } }, { 'If-Match': created.json.revision });
  expect(write.status).toBe(404);
  // ...but the save is still the player's.
  expect((await player.get<MySave[]>('/me/saves')).find((s) => s.workId === work.id)).toMatchObject({ slot: 'offline', revision: created.json.revision });
  expect((await player.get<Save>(`/me/saves/${work.id}/offline`)).data).toEqual({ launches: 7 });
  const exported = await player.call<{ saves: { workId: string; slot: string }[] }>('GET', '/me/saves/export');
  expect(exported.headers.get('content-disposition')).toBe('attachment; filename=ayrport-saves.json');
  expect(exported.json.saves).toContainEqual(expect.objectContaining({ workId: work.id, slot: 'offline' }));
  const stale = await player.call('DELETE', `/me/saves/${work.id}/offline`, undefined, { 'If-Match': '"00000000000000000000000000000000"' });
  expect(stale.status).toBe(412);

  const { context, page } = await signIn(browser, 'player', { path: '/me/saves' });
  const card = page.locator('article', { has: page.getByRole('heading', { name: work.title }) });
  await expect(card).toContainText('Slot offline');
  await card.getByRole('button', { name: 'Delete slot offline' }).click();
  await page.getByRole('button', { name: 'Delete save', exact: true }).click();
  await expect(card).toHaveCount(0);
  expect((await player.get<MySave[]>('/me/saves')).filter((s) => s.workId === work.id)).toEqual([]);
  await context.close();
});
