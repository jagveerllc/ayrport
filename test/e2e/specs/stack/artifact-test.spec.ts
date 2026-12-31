import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { Api, type Launch } from '../../lib/api.ts';
import { redeem, ticketOf, workFile } from '../../lib/delivery.ts';
import { packProject, publishingWorkspace, textProject, unique } from '../../lib/works.ts';

test('open an exact private revision, revoke it, then make an inactive version of it', async () => {
  const publisher = new Api('publisher');
  const workspace = await publishingWorkspace(publisher);
  const files = {
    'cues.vtt': 'WEBVTT\n\n00:00.000 --> 00:03.000\nWaves',
    'index.html': '<!doctype html><html lang="en"><title>Sea light</title><main>Opening</main><script src="scene.js"></script></html>',
    'scene.js': 'document.querySelector("main").textContent = "Sea light";',
  };
  const project = textProject('Sea light', files);
  const created = await publisher.createWork(workspace, unique('Sea light'), project);
  const base = `/workspaces/${workspace}/works/${created.id}`;
  const { revision } = await publisher.get<{ revision: string }>(base + '/draft');
  const revisions = { revision, releaseRevision: '0' };
  expect((await publisher.call('POST', base + '/builds', { ...revisions, revision: randomUUID() })).status).toBe(409);

  /** Opens the draft at an address of its own, as the editor's frame does (artifact-workspace.spec.ts). */
  const open = async () => {
    const launch = await publisher.post<Launch>(base + '/builds', revisions);
    const { status, cookie } = await redeem(ticketOf(launch));
    expect(status).toBe(204);
    const get = (path: string, options: { method?: 'HEAD'; range?: string } = {}) =>
      workFile(new URL(launch.origin).host, path, { cookie, ...options });
    for (const [path, text] of Object.entries(files)) expect((await get('/' + path)).text).toBe(text);
    expect((await get('/api/config')).status).toBe(404);
    for (const method of [undefined, 'HEAD'] as const)
      expect((await get('/cues.vtt', { method })).headers['content-type']).toMatch(/^text\/vtt/);
    const part = await get('/scene.js', { range: 'bytes=0-7' });
    expect([part.status, part.text]).toEqual([206, 'document']);
    return { id: launch.launchId, get };
  };
  const first = await open();
  await publisher.ok('DELETE', `${base}/builds/${first.id}`);
  expect((await first.get('/index.html')).status).toBe(404);
  expect(await publisher.releases(workspace, created.id)).toHaveLength(0);

  const second = await open();
  const version = await publisher.upload(workspace, await packProject(project), created.id, revision);
  expect(version.status, version.detail ?? '').toBe('Ready');
  expect(version.workId).toBe(created.id);
  expect((await second.get('/index.html')).status, 'a test ends with the next version').toBe(404);
  expect((await publisher.work(workspace, created.id)).activeReleaseId).toBeNull();
  expect(await publisher.get(base + '/draft')).toMatchObject({ revision, releaseRevision: '1' });
});
