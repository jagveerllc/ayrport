// An assistant edits private source, hands off attachments and publishes reviewed multimedia releases.
import { once } from 'node:events';
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';
import { expect, test, type Browser, type Page } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { Assistant, type ToolResult } from '../../lib/assistant.ts';
import { APP, RUN } from '../../lib/env.ts';
import { nextVersion, publishingWorkspace, textProject } from '../../lib/works.ts';
import { movingCircle, screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { play } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';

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

/** What the assistant's `ayr.json` says, also whom the title is for: without that nobody can publish it. */
const saidOf = (title: string) => ({ path: 'ayr.json', content: textProject(title, {}).files[0]!.text });

test('an assistant edits an approved project and the creator opens the exact revision in Studio', async ({ browser }) => {
  const editor = await Assistant.of(publisher, ['ayrport.read', 'ayrport.write', 'ayrport.project']);
  const project = (text: string) => textProject('A crossing', { 'index.html': text });
  const { titleId } = await editor.tool<{ titleId: string }>('ayrport_create_project', {
    title: `A crossing ${RUN}`, project: project('<p>First light</p>'), requestId: crypto.randomUUID(),
  });
  const { revision, releaseRevision } = await editor.tool<{ revision: string; releaseRevision: string }>(
    'ayrport_read_project', { titleId });
  const update = { titleId, revision, releaseRevision, project: project('<p>Last light</p>') };
  const saved = await editor.tool<{ revision: string }>('ayrport_save_project', update);
  await expect(editor.tool('ayrport_save_project', update)).rejects.toThrow(/draft-conflict/);
  const { url } = await editor.tool<{ url: string }>('ayrport_prepare_preview', {
    titleId, releaseRevision, revision: saved.revision,
  });
  expect(url).not.toContain('ticket');
  const { page, context } = await signIn(browser, 'publisher', { path: new URL(url).pathname + new URL(url).search });
  await expect(page.getByLabel('Edit index.html', { exact: true })).toHaveValue('<p>Last light</p>');
  await context.close();
});

test('a connection that may only read is offered no tool that changes something, and refused one it remembers', async () => {
  const reader = await Assistant.of(publisher, ['ayrport.read']);
  const { tools } = await reader.send<{ tools: { name: string; annotations: { readOnlyHint: boolean } }[] }>('tools/list', {});
  expect(tools.map((tool) => tool.name)).toContain('ayrport_context');
  expect(tools.filter((tool) => !tool.annotations.readOnlyHint)).toEqual([]);
  for (const name of ['ayrport_save_artifact', 'ayrport_save_artwork', 'ayrport_create_project', 'ayrport_save_project', 'ayrport_publish']) {
    const refusal = await reader.send<ToolResult<unknown>>('tools/call', { name, arguments: {} });
    expect(refusal, name).toMatchObject({ isError: true, content: [{ text: expect.stringContaining('unavailable to this connection') }] });
  }
});

test('a small game is played, and a larger one comes from the assistant’s shell', async ({ browser }) => {
  const title = `Gates ${RUN}`;
  const first = await assistant.tool('ayrport_save_artifact', {
    title, files: [
      saidOf(title),
      { path: 'index.html', content: '<!doctype html><title>Gates</title><script src="game.js" defer></script><p id="boat"></p>' },
      { path: 'game.js', content: 'document.querySelector("#boat").textContent = "The boat floats."' },
    ],
  });
  await assistant.publish(await assistant.ready(first));
  const { context, page } = await visitor(browser);
  await spend('launch', 2);
  await page.goto(`${APP}/artifacts/${first.titleId}/open`);
  await expect(page.frameLocator('iframe[data-testid="work-frame"]').locator('#boat')).toHaveText('The boat floats.', { timeout: 30_000 });

  // Without files the tool asks for an .ayr file. The published version stays until the new one is published.
  const second = await assistant.tool('ayrport_save_artifact', { titleId: first.titleId });
  expect(second.missingFiles).toMatchObject([{ index: 0, kind: 'build' }]);
  const { address, key: link, command } = second.upload!;
  expect(command).toBe(`curl -X POST -T FILE -H 'X-Upload-Link: ${link}' ${address}/files/0`);
  const sent = await fetch(`${address}/files/0`, { method: 'POST', headers: { 'X-Upload-Link': link }, body: new Blob([new Uint8Array(await nextVersion(await publisher.work(workspaceId, first.titleId), `chat-${RUN}`))]) });
  expect(sent.status, await sent.text()).toBe(200);
  const update = await assistant.ready(second);
  expect((await publisher.work(workspaceId, first.titleId)).activeReleaseId).not.toBe(update.releaseId);
  await assistant.publish(update);
  await play(page, first.titleId);
  await context.close();
});

test('the logo, a drawing and a screenshot of a game go to its page', async ({ browser }) => {
  const title = `Night ferry ${RUN}`;
  const work = await assistant.ready(await assistant.tool('ayrport_save_artifact', { title, files: [saidOf(title), { path: 'index.html', content: '<!doctype html><title>Ferry</title><p>All aboard.</p>' }] }));
  // The assistant draws one, and the person drops the rest on the link's page.
  await spend('media', 3);
  const saved = await assistant.tool('ayrport_save_artwork', {
    titleId: work.titleId, logoAltText: 'A small ferry.',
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

  await assistant.publish(work);
  const listing = await publicPage(browser, `/artifacts/${work.titleId}`, title);
  // The cover stays the file's own.
  await expect(listing.locator('.title-picture')).toHaveAttribute('alt', 'A plain color.');
  await expect(listing.locator('.shot')).toHaveCount(2);
  await expect(listing.getByRole('button', { name: 'Enlarge image: A ferry between two moons.' })).toBeVisible();
  await listing.getByRole('button', { name: 'Enlarge image: The first crossing.' }).click();
  await expect(listing.locator('.gallery-dialog-image')).toHaveAttribute('src', /\/full$/);
  await expect.poll(() => listing.locator('.gallery-dialog-image').evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0);
  await listing.context().close();
});

test('a picture goes into the box that the chat shows', async ({ page }) => {
  const title = `Two suns ${RUN}`;
  const { titleId } = await assistant.ready(await assistant.tool('ayrport_save_artifact', {
    title, files: [{ path: 'index.html', content: '<p>Two suns</p>' }],
  }));
  const result = await assistant.call('ayrport_save_artwork', {
    titleId, pictures: [{ altText: 'A sun that moves.', svg: movingCircle.toString() }, { altText: 'A blue field.' }],
  });
  const saved = result.structuredContent;
  expect(saved.missingFiles).toMatchObject([{ index: 1, description: 'A blue field.' }]);
  const { contents: [box] } = await assistant.send<{ contents: { text: string }[] }>('resources/read', { uri: 'ui://ayrport/works.html' });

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

  expect((await assistant.ready(saved)).titleId).toBe(titleId);
});

test('a link that never was one opens nothing', async ({ browser }) => {
  const { context, page } = await visitor(browser, `/send#ayrport_send_${'A'.repeat(43)}`);
  await expect(page.getByTestId('send-ended')).toBeVisible();
  await context.close();
});
