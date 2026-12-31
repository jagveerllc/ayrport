import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { spend } from '../../lib/pace.ts';
import { signIn, visitor } from '../../lib/session.ts';
import { ayrFile, publishPublic, publishingWorkspace, readyWork, titleOf } from '../../lib/works.ts';

/** A page that says what its first heading is told to. */
const page = (heading: string, script: string) =>
  `<!doctype html><html lang="en"><title>${heading}</title><h1>${heading}</h1><script type="module">${script}</script></html>`;

test('Explore shows a preview as soon as its title is public, pauses it and opens the whole title where it goes on', async ({ page: tab }) => {
  const maker = new Api('publisher');
  const visitor = new Api();
  const workspace = await publishingWorkspace(maker);
  const file = await ayrFile({
    title: titleOf('pier'), action: 'read', categories: ['picture', 'lesson'],
    chapters: [{ id: 'sunset', title: 'Sunset', entry: 'index.html?at=sunset' }],
    previews: [{ id: 'walk', mode: 'excerpt', title: 'The first steps', seconds: 15, entry: 'walk/index.html?from=dusk', continueAt: 'sunset' }],
  }, {
    'index.html': page('The whole story', 'document.querySelector("h1").append(" at ", new URLSearchParams(location.search).get("at") ?? "noon")'),
    'walk/index.html': page('First steps', 'document.querySelector("h1").append(" from ", new URLSearchParams(location.search).get("from"))'),
  });
  const work = await readyWork(maker, workspace, 'pier', file);
  const find = async () => (await visitor.get<{ items: { id: string }[] }>('/works?category=lesson')).items.filter((w) => w.id === work.id);
  const previews = () => visitor.get<{ previewId: string }[]>(`/works/${work.id}/previews`);
  expect(await find()).toEqual([]);
  expect((await visitor.launch(work.id, { preview: 'walk' })).status).toBe(404);

  await publishPublic(maker, work);
  expect(await find()).toMatchObject([{ action: 'read', categories: ['picture', 'lesson'] }]);
  expect(await previews()).toMatchObject([{ preview: 'walk', mode: 'excerpt', title: 'The first steps', continueAt: 'sunset' }]);
  expect((await visitor.launch(work.id, { preview: 'another' })).status).toBe(404);

  await spend('launch', 6);
  await tab.goto(`${APP}/explore?work=${work.id}&preview=walk`);
  const frame = tab.locator('app-preview-frame iframe');
  const heading = frame.contentFrame().getByRole('heading');
  await expect(heading).toHaveText('First steps from dusk', { timeout: 30_000 });
  const first = await heading.evaluate(() => location.origin);
  await tab.getByTestId('explore-pause').click();
  await expect(tab.getByRole('button', { name: 'Resume' }).first()).toBeVisible();
  await expect(heading, 'it stands still where it is').toHaveText('First steps from dusk');
  await tab.reload();
  await expect(heading).toHaveText('First steps from dusk', { timeout: 30_000 });
  expect(await heading.evaluate(() => location.origin), 'every start has an address of its own').not.toBe(first);

  await tab.getByTestId('full-title').click();
  await expect(frame).toHaveCount(0);
  await expect(tab.locator('iframe:not([hidden])').contentFrame().getByRole('heading')).toHaveText('The whole story at sunset', { timeout: 30_000 });

  // Its maker turns it off, and the title stays.
  await maker.put(`/workspaces/${workspace}/works/${work.id}/previews/walk`, { shown: false });
  expect(await previews()).toEqual([]);
  expect((await visitor.launch(work.id, { preview: 'walk' })).status).toBe(404);
  expect((await visitor.launch(work.id)).status).toBe(200);
});

test('a title opens without one part of the app asking for the next', async ({ page: tab }) => {
  const maker = new Api('publisher');
  const file = await ayrFile({ title: titleOf('quick'), action: 'read', categories: ['story'] }, { 'index.html': page('The end', '') });
  const work = await publishPublic(maker, await readyWork(maker, await publishingWorkspace(maker), 'quick', file));
  const path = `/artifacts/${work.id}/open`;
  const named = [...(await (await tab.request.get(APP + path)).text()).matchAll(/<link rel="modulepreload" href="([^"]+)">/g)].map(([, name]) => name);
  const parts: string[] = [];
  tab.on('request', (request) => {
    const { origin, pathname } = new URL(request.url());
    if (origin === APP && /\/chunk-[^/]+\.js$/.test(pathname)) parts.push(pathname.slice(1));
  });
  await spend('launch', 1);
  await tab.goto(APP + path);
  await expect(tab.getByTestId('work-frame').contentFrame().getByRole('heading')).toHaveText('The end', { timeout: 30_000 });
  expect(named.length).toBeGreaterThan(10);
  expect(parts.toSorted()).toEqual(named.toSorted());
});

test('a maker tries the previews and sees the scoreboards of a version before anybody else gets it', async ({ browser }) => {
  const maker = new Api('publisher');
  const workspace = await publishingWorkspace(maker);
  const file = await ayrFile({
    title: titleOf('gallery'), action: 'play', categories: ['game'], uses: ['scores'],
    boards: [{ id: 'rooms', title: 'Rooms seen', order: 'highest', format: 'number' }],
    previews: [{ id: 'hall', mode: 'excerpt', title: 'The first hall', seconds: 15, entry: 'hall.html' }],
  }, { 'index.html': page('All the rooms', ''), 'hall.html': page('The hall', '') });
  const { workId } = await maker.ready(workspace, file);

  const { context, page: tab } = await signIn(browser, 'publisher', { path: '/studio' });
  await tab.getByRole('link', { name: titleOf('gallery') }).first().click();
  await expect(tab.getByTestId('publish-steps')).toContainText('Try the selected version in the private preview.');
  await tab.getByRole('tab', { name: 'Previews' }).click();
  await expect(tab.getByTestId('chosen-version').filter({ visible: true })).toContainText('Not live');
  await tab.getByTestId('studio-previews').getByRole('button', { name: 'Try it' }).click();
  await expect(tab.getByRole('dialog').locator('iframe').contentFrame().getByRole('heading')).toHaveText('The hall', { timeout: 30_000 });
  await tab.keyboard.press('Escape');
  await tab.getByRole('tab', { name: 'Scores' }).click();
  await expect(tab.getByTestId('studio-boards')).toContainText('Rooms seen');
  expect((await new Api().launch(workId, { preview: 'hall' })).status).toBe(404);
  await context.close();
});

test('a title that saves nothing says nothing about saves', async ({ browser }) => {
  const maker = new Api('publisher');
  const file = await ayrFile({ title: titleOf('haiku'), action: 'read', categories: ['poem'] }, { 'index.html': page('A haiku', '') });
  const poem = await publishPublic(maker, await readyWork(maker, await publishingWorkspace(maker), 'haiku', file));
  const { context, page: tab } = await visitor(browser, `/artifacts/${poem.id}`);
  await expect(tab.getByRole('heading', { level: 1 })).toHaveText(poem.title);
  await expect(tab.locator('main')).not.toContainText('progress');
  await tab.getByRole('link', { name: 'Read' }).first().click();
  await expect(tab.getByTestId('work-frame').contentFrame().getByRole('heading')).toHaveText('A haiku', { timeout: 30_000 });
  await expect(tab.getByTestId('save-status')).toHaveCount(0);
  await expect(tab.locator('main')).not.toContainText('progress');
  await context.close();
});
