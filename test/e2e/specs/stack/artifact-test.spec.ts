import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { publishingWorkspace } from '../../lib/games.ts';
import { signIn } from '../../lib/session.ts';
import { zip } from '../../lib/zip.ts';

test('test an exact private revision, revoke it, then create an inactive version', async ({ browser }) => {
  const publisher = new Api('publisher');
  const contract = await publisher.get<{version: number; releaseSchema: number; projectFormat: string; studio: boolean}>('/artifacts/v1');
  expect(contract).toMatchObject({ version: 1, releaseSchema: 3, projectFormat: 'artifact-v1', studio: true });
  const workspace = await publishingWorkspace(publisher);
  const games = `/workspaces/${workspace}/games`;
  const files = [
    { path: 'cues.vtt', text: 'WEBVTT\n\n00:00.000 --> 00:03.000\nWaves' },
    { path: 'index.html', text: '<main>Opening</main><script src="scene.js"></script>' },
    { path: 'scene.js', text: 'document.querySelector("main").textContent="Sea light";' },
    { path: 'ayrport-game.json', text: '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}' },
  ];
  const initialDraft = { kit: 'artifact-v1', recipe: 'static-v1', files };
  const created = await publisher.ok<{ id: string }>(
    'POST',
    games,
    {
      kind: 'game',
      title: 'Sea light',
      initialDraft,
    },
    { 'Idempotency-Key': randomUUID() },
  );
  const base = games + '/' + created.id;
  const { revision } = await publisher.get<{ revision: string }>(base + '/draft');
  const revisions = { revision, releaseRevision: '0' };
  const builds = base + '/builds';
  const start = () => publisher.ok<{ id: string; embedUrl: string }>('POST', builds, revisions);
  expect((await publisher.call('POST', builds, { ...revisions, revision: randomUUID() })).status).toBe(409);
  const { page, context } = await signIn(browser, 'publisher');
  await page.goto(APP);
  const open = async () => {
    const run = await start();
    const url = new URL(run.embedUrl);
    expect(url.origin).not.toBe(new URL(APP).origin);
    await page.evaluate((src) => {
      document.querySelector('#studio-test')?.remove();
      const frame = document.createElement('iframe');
      frame.id = 'studio-test';
      frame.sandbox.add('allow-scripts', 'allow-same-origin');
      frame.src = src;
      document.body.appendChild(frame);
    }, run.embedUrl);
    const frame = page.frameLocator('#studio-test');
    await expect(frame.locator('main')).toHaveText('Sea light', { timeout: 30000 });
    const status = (path: string) =>
      frame.locator('main').evaluate(async (_, path) => (await fetch(path)).status, path);
    expect(await status('/api/config')).toBe(404);
    expect(await status('/scene.js')).toBe(200);
    for (const method of ['GET', 'HEAD']) {
      const type = await frame.locator('main').evaluate(async (_, method) =>
        (await fetch('/cues.vtt', { method })).headers.get('Content-Type'), method);
      expect(type).toMatch(/^text\/vtt/);
    }
    expect(
      await frame.locator('main').evaluate(async () => {
        const range = await fetch('/scene.js', { headers: { Range: 'bytes=0-7' } });
        return [range.status, await range.text(), (await fetch('/scene.js', { method: 'HEAD' })).status];
      }),
    ).toEqual([206, 'document', 200]);
    return { run, status };
  };
  const first = await open();
  await publisher.ok('DELETE', builds + '/' + first.run.id);
  expect(await first.status('/index.html')).toBe(404);
  expect(await publisher.releases(workspace, created.id)).toHaveLength(0);
  const second = await open();
  const data = zip(files.map(({ path, text }) => ({ name: path, data: text })));
  const headers = {
    'Ayrport-Project-Mode': 'full',
    'If-Ayrport-Draft-Revision': revision,
    'If-Ayrport-Release-Revision': '0',
    'Ayrport-Release-Schema': '3',
  };
  const stopped = await publisher.call('POST', base + '/uploads', data, {
    ...headers,
    'If-Ayrport-Build': first.run.id,
  });
  expect(stopped).toMatchObject({ status: 409, json: { code: 'test-expired' } });
  const version = await publisher.upload(workspace, created.id, data, {
    ...headers,
    'If-Ayrport-Build': second.run.id,
  });
  expect(version.status, version.errorCode ?? '').toBe('Ready');
  expect(await second.status('/index.html')).toBe(404);
  expect((await publisher.game(workspace, created.id)).activeReleaseId).toBeNull();
  expect(await publisher.get(base + '/draft')).toMatchObject({ revision, releaseRevision: '1' });
  await context.close();
});
