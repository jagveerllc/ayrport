// What someone makes in a chat goes onto Ayrport (docs/agents.md): an assistant saves a game, a story, a poem, graphics
// and a track with its tools and publishes them when it is asked. The files it can't hand over come from the person, on
// the link's page without signing in or in the box that the chat shows, or from the assistant's shell.
import { once } from 'node:events';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { expect, test, type Browser, type Page } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { Assistant } from '../../lib/assistant.ts';
import { APP, RUN } from '../../lib/env.ts';
import { markedZip, publishingWorkspace } from '../../lib/games.ts';
import { movingCircle, screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { play } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';
import { wav } from '../../lib/works.ts';

const publisher = new Api('publisher');
let workspaceId = '';
let assistant: Assistant;

/** Opens a public page as somebody without an account. */
async function publicPage(browser: Browser, path: string, title: string): Promise<Page> {
  const { page } = await visitor(browser, path);
  await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  return page;
}

test.beforeAll(async () => {
  workspaceId = await publishingWorkspace(publisher);
  assistant = await Assistant.of(publisher);
});

test('a poem goes from the chat to its public page', async ({ browser }) => {
  const title = `Low water ${RUN}`;
  const saved = await assistant.tool('ayrport_save_poem', { title, text: 'The tide goes out\n  and takes its time.', details: { author: 'A. Poet' } });
  expect(saved.status).toBe('Ready');
  expect((await publisher.game(workspaceId, saved.titleId)).isPublished).toBe(false);
  await assistant.publish(saved);
  const page = await publicPage(browser, `/poetry/${saved.titleId}`, title);
  await expect(page.getByText('and takes its time.')).toBeVisible();
  await page.context().close();
});

test('a story of scenes and choices is read in its preview', async ({ browser }) => {
  await spend('upload');
  const saved = await assistant.ready(await assistant.tool('ayrport_save_story', {
    title: `The lamp ${RUN}`, description: 'A night at the lighthouse.',
    scenes: [
      { title: 'The stairs', text: 'The lamp is out.\n\nSomebody has to climb.', svg: movingCircle.toString(), altText: 'A lamp that swings.',
        choices: [{ label: 'Climb', next: 'top' }, { label: 'Wait', next: 'morning' }] },
      { id: 'top', title: 'At the top', text: 'The light comes on.' },
      { id: 'morning', title: 'Morning', text: 'The ships went another way.' },
    ],
  }));
  const { context, page } = await signIn(browser, 'publisher');
  await spend('launch', 2);
  await page.goto(saved.previewUrl!);
  const reader = page.frameLocator('[data-testid="story-frame"]');
  await expect(reader.locator('#passage p')).toHaveText(['The lamp is out.', 'Somebody has to climb.'], { timeout: 30_000 });
  await expect.poll(() => reader.locator('#figure img').evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(400);
  await reader.getByRole('button', { name: 'Climb' }).click();
  await expect(reader.locator('#passage')).toHaveText('The light comes on.');
  await context.close();
});

test('a small game is played, and a larger one comes from the assistant’s shell', async ({ browser }) => {
  await spend('upload', 2);
  const title = `Gates ${RUN}`;
  // It uses the game SDK without having it, so Ayrport adds it.
  const first = await assistant.tool('ayrport_save_game', {
    title, files: [
      { path: 'index.html', content: '<!doctype html><title>Gates</title><script src="ayrport.v2.js"></script><script src="game.js" defer></script><p id="boat"></p>' },
      { path: 'game.js', content: 'Ayrport.capabilities().then(({ canAutosaveLocally }) => { document.querySelector("#boat").textContent = `The boat floats. ${canAutosaveLocally}` })' },
    ],
  });
  await assistant.publish(await assistant.ready(first));
  const { context, page } = await visitor(browser);
  await spend('launch', 2);
  await page.goto(`${APP}/games/${first.titleId}/play`);
  await expect(page.frameLocator('iframe[data-testid="game-frame"]').locator('#boat')).toHaveText('The boat floats. true', { timeout: 30_000 });

  // Without files the tool asks for a ZIP. The published version stays until the new one is published.
  const second = await assistant.tool('ayrport_save_game', { titleId: first.titleId, version: '2.0' });
  expect(second.missingFiles).toMatchObject([{ index: 0, kind: 'build' }]);
  const { address, key: link, command } = second.upload!;
  expect(command).toBe(`curl -X POST -T FILE -H 'X-Upload-Link: ${link}' ${address}/files/0`);
  const sent = await fetch(`${address}/files/0`, { method: 'POST', headers: { 'X-Upload-Link': link }, body: new Blob([new Uint8Array(markedZip(`chat-${RUN}`))]) });
  expect(sent.status, await sent.text()).toBe(200);
  const update = await assistant.ready(second);
  expect((await publisher.game(workspaceId, first.titleId)).activeReleaseId).not.toBe(update.releaseId);
  await assistant.publish(update);
  await play(page, first.titleId);
  await context.close();
});

test('the recording and cover of a track come over the link, without signing in', async ({ browser }) => {
  const title = `Night bus ${RUN}`;
  const saved = await assistant.tool('ayrport_save_track', {
    title, coverAltText: 'A bus in the rain.', lyrics: 'Last stop, last light.', sampleStartSeconds: 1, sampleSeconds: 5, details: { author: 'The Band' },
  });
  expect([saved.status, saved.previewUrl]).toEqual(['Waiting', null]);
  await spend('media', 2);
  const { page } = await visitor(browser, new URL(saved.upload!.page).pathname + new URL(saved.upload!.page).hash);
  await expect(page.getByText(title)).toBeVisible();
  // What isn't a recording is refused, and the place stays free.
  await page.getByLabel('Recording').setInputFiles({ name: 'song.mp3', mimeType: 'audio/mpeg', buffer: Buffer.from('not a song, whatever its name says') });
  await expect(page.getByText('Choose an MP3 or PCM WAV file.')).toBeVisible();
  await page.getByLabel('Recording').setInputFiles({ name: 'song.wav', mimeType: 'audio/wav', buffer: wav(8) });
  await page.getByLabel('A bus in the rain.').setInputFiles({ name: 'cover.png', mimeType: 'image/png', buffer: screenshot() });
  await expect(page.getByTestId('send-done')).toBeVisible({ timeout: 30_000 });

  await assistant.publish(await assistant.ready(saved));
  await page.reload();
  await expect(page.getByTestId('send-ended')).toBeVisible();
  await page.context().close();
  const track = await publicPage(browser, `/music/${saved.titleId}`, title);
  await expect(track.getByText('Last stop, last light.')).toBeAttached();
  await track.context().close();
});

test('the logo, cover and screenshot of a game go to its page', async ({ browser }) => {
  const title = `Night ferry ${RUN}`;
  await spend('upload', 2);
  const game = await assistant.ready(await assistant.tool('ayrport_save_game', { title, files: [{ path: 'index.html', content: '<!doctype html><title>Ferry</title><p>All aboard.</p>' }] }));
  // The cover is drawn, and the person drops the rest on the link's page.
  await spend('media', 3);
  const saved = await assistant.tool('ayrport_save_artwork', {
    titleId: game.titleId, logoAltText: 'A small ferry.',
    pictures: [{ altText: 'A ferry between two moons.', svg: movingCircle.toString() }, { altText: 'The first crossing.', kind: 'screenshot' }],
  });
  expect(saved.missingFiles).toMatchObject([{ index: 0, role: 'logo' }, { index: 2, role: 'screenshot' }]);
  const { page } = await visitor(browser, new URL(saved.upload!.page).pathname + new URL(saved.upload!.page).hash);
  await expect(page.getByText('Everyone who can open this title sees its pictures.')).toBeVisible();
  await page.getByLabel('A small ferry.').setInputFiles({ name: 'logo.png', mimeType: 'image/png', buffer: screenshot() });
  await page.getByLabel('The first crossing.').setInputFiles({ name: 'crossing.png', mimeType: 'image/png', buffer: screenshot() });
  await expect(page.getByTestId('send-done')).toBeVisible({ timeout: 30_000 });
  await page.context().close();
  await assistant.ready(saved);

  await assistant.publish(game);
  const listing = await publicPage(browser, `/games/${game.titleId}`, title);
  // The cover moves, but not on the page.
  await expect(listing.locator('.title-picture')).toHaveAttribute('src', /\/preview$/);
  await expect(listing.locator('.title-picture')).toHaveAttribute('alt', 'A ferry between two moons.');
  await expect(listing.locator('.shot')).toHaveCount(1);
  await listing.getByRole('button', { name: 'Enlarge image: The first crossing.' }).click();
  await expect(listing.locator('.gallery-dialog-image')).toHaveAttribute('src', /\/full$/);
  await expect.poll(() => listing.locator('.gallery-dialog-image').evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0);
  await listing.context().close();
});

test('a picture goes into the box that the chat shows', async ({ page }) => {
  const title = `Two suns ${RUN}`;
  await spend('upload');
  const result = await assistant.call('ayrport_save_graphic', {
    title, details: { author: 'A. Painter' }, pictures: [{ altText: 'A sun that moves.', svg: movingCircle.toString() }, { altText: 'A blue field.' }],
  });
  const saved = result.structuredContent;
  expect(saved.missingFiles).toMatchObject([{ index: 1, description: 'A blue field.' }]);
  const { contents: [box] } = await assistant.send<{ contents: { text: string }[] }>('resources/read', { uri: 'ui://ayrport/games.html' });

  // A chat, as MCP Apps describe it: a frame without an origin of its own, which gets the tool's answer in a message.
  // Chrome lets only a page from this machine call the stack on it, so the chat has a server too.
  const chatServer = createServer((_, answer) => answer.setHeader('Content-Type', 'text/html')
    .end('<!doctype html><iframe sandbox="allow-scripts" style="width:600px;height:600px"></iframe>')).listen(0, '127.0.0.1');
  await once(chatServer, 'listening');
  await page.goto(`http://127.0.0.1:${(chatServer.address() as AddressInfo).port}/`);
  await page.evaluate(({ html, answer }) => {
    const frame = document.querySelector('iframe')!;
    const heard: unknown[] = [];
    Object.assign(window, { heard });
    addEventListener('message', ({ data }) => {
      heard.push(data);
      const send = (message: object) => frame.contentWindow!.postMessage({ jsonrpc: '2.0', ...message }, '*');
      if (data.method === 'ui/initialize') send({ id: data.id, result: {} });
      if (data.method === 'ui/notifications/initialized') send({ method: 'ui/notifications/tool-result', params: answer });
    });
    frame.srcdoc = html;
  }, { html: box!.text, answer: result });
  const chat = page.frameLocator('iframe');
  await expect(chat.getByRole('heading', { name: title })).toBeVisible();
  await spend('media', 2);
  await chat.getByLabel('A blue field.').setInputFiles({ name: 'field.png', mimeType: 'image/png', buffer: screenshot() });
  await expect(chat.getByText('Everything arrived')).toBeVisible({ timeout: 30_000 });
  // The assistant hears of it without the person typing anything.
  await expect.poll(() => page.evaluate(() => JSON.stringify((window as unknown as { heard: unknown[] }).heard)))
    .toContain(`I added the files to ${title} on Ayrport.`);

  chatServer.close();

  const { previewUrl } = await assistant.ready(saved);
  expect(previewUrl).toContain(`/graphics/${saved.titleId}?preview=true`);
});

test('a link that never was one opens nothing', async ({ browser }) => {
  const { context, page } = await visitor(browser, `/send#ayrport_send_${'A'.repeat(43)}`);
  await expect(page.getByTestId('send-ended')).toBeVisible();
  await context.close();
});
