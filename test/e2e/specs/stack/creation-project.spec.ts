import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api, type Launch } from '../../lib/api.ts';
import { gameFile, redeem, ticketOf } from '../../lib/delivery.ts';
import { ROOT } from '../../lib/env.ts';
import { unique } from '../../lib/games.ts';
import { unzip } from '../../lib/zip.ts';

// Both run.sh and Cloud Build run test/creation/kits/build.mjs before starting the stack.
const single = process.env['AYRPORT_PROJECT_ZIP'];
const build = `${ROOT}test/e2e/.build/kit.zip`;
const projects = single ? { Studio: single } : { Lantern: build, Ember: build + '.ember' };

for (const [name, fixture] of Object.entries(projects)) {
  test(`${name} source follows its exact approved ZIP and private preview`, () => verifyProject(name, fixture));
}

async function verifyProject(name: string, fixture: string) {
  const owner = new Api('publisher');
  const viewer = new Api('viewer');
  const content: unknown = JSON.parse(readFileSync(fixture + '.json', 'utf8'));
  const zip = readFileSync(fixture);
  const { id } = await team(`workshop-${name.toLowerCase()}`, `${name} games`, owner.name, { viewer: 'Viewer' });
  const base = `/workspaces/${id}/games`;
  const game = await owner.post<{ id: string }>(base, { title: unique(name), kind: 'game' });
  const item = base + '/' + game.id;
  const guard = { 'If-Ayrport-Release-Revision': '0' };
  const draft = await owner.call<{ revision: string }>('PUT', item + '/draft', { content, revision: null, files: [] }, guard);
  expect(draft.status, draft.text).toBe(200);
  const headers = { ...guard, 'If-Ayrport-Draft-Revision': draft.json.revision, 'Ayrport-Project-Mode': 'free' };
  const upload = await owner.upload(id, game.id, zip, headers);
  expect(upload.status, upload.errorCode ?? '').toBe('Ready');
  const release = upload.releaseId;
  expect(release).toBeTruthy();
  const source = item + '/releases/' + release + '/source';
  expect(await owner.get(source)).toMatchObject({
    content, mode: 'free', revision: draft.json.revision, outputSha256: createHash('sha256').update(zip).digest('hex')
  });
  expect((await viewer.call('GET', source)).status).toBe(404);
  const preview = `/games/${game.id}/launch?preview=true&release=${release}`;
  expect((await viewer.call('POST', preview)).status).toBe(404);
  const ticket = ticketOf(await owner.post<Launch>(preview));
  const session = await redeem(ticket);
  expect(session.status).toBe(204);
  const files = unzip(zip);
  for (const name of ['index.html', 'launch.js', 'runtime.js']) {
    const file = await gameFile(ticket.host, '/' + name, { cookie: session.cookie });
    expect(file.status).toBe(200);
    expect(file.body).toEqual(files.get(name));
  }
  expect((await gameFile(ticket.host, '/source', { cookie: session.cookie })).status).toBe(404);
}
