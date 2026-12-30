import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api, type Launch, type Upload } from '../../lib/api.ts';
import { gameFile, redeem, ticketOf } from '../../lib/delivery.ts';
import { unique } from '../../lib/games.ts';

// Set to the exact build produced by test/creation/kits/build.mjs on a projects-enabled installation.
const fixture = process.env['AYRPORT_PROJECT_ZIP'];

test('native game source follows its exact approved ZIP and private preview', async () => {
  test.skip(!fixture, 'Requires the optional local Studio project fixture');
  const owner = new Api('publisher');
  const viewer = new Api('viewer');
  const content: unknown = JSON.parse(readFileSync(fixture + '.json', 'utf8'));
  const zip = readFileSync(fixture!);
  const { id } = await team('workshop', 'Studio games', owner.name, { viewer: 'Viewer' });
  const base = `/workspaces/${id}/games`;
  const game = await owner.post<{ id: string }>(base, { title: unique('Lantern'), kind: 'game' });
  const item = base + '/' + game.id;
  const guard = { 'If-Ayrport-Release-Revision': '0' };
  const draft = await owner.call<{ revision: string }>('PUT', item + '/draft', { content, revision: null, files: [] }, guard);
  expect(draft.status, draft.text).toBe(200);
  const headers = { ...guard, 'If-Ayrport-Draft-Revision': draft.json.revision, 'Ayrport-Project-Mode': 'free' };
  const upload = await owner.call<Upload>('POST', item + '/uploads', zip, headers);
  expect([200, 201, 202], upload.text).toContain(upload.status);
  const status = () => owner.get<Upload>(item + '/uploads/' + upload.json.id);
  await expect.poll(async () => (await status()).status, { timeout: 90000 }).toBe('Ready');
  const release = (await status()).releaseId;
  const source = item + '/releases/' + release + '/source';
  expect(await owner.get(source)).toMatchObject({
    content, mode: 'free', revision: draft.json.revision, outputSha256: createHash('sha256').update(zip).digest('hex')
  });
  expect((await viewer.call('GET', source)).status).toBe(404);
  const ticket = ticketOf(await owner.post<Launch>(`/games/${game.id}/launch?preview=true&release=${release}`));
  const session = await redeem(ticket);
  expect(session.status).toBe(204);
  const page = await gameFile(ticket.host, '/index.html', { cookie: session.cookie });
  expect(page.text).toContain('runtime.js');
  expect((await gameFile(ticket.host, '/source', { cookie: session.cookie })).status).toBe(404);
});
