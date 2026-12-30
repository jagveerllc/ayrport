import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { unique } from '../../lib/games.ts';

test('a concurrent retry of a starter creates one title and a private editable draft', async () => {
  const owner = new Api('publisher');
  const viewer = new Api('viewer');
  const { id } = await team('start', 'Studio starters', owner.name, { viewer: 'Viewer' });
  const base = `/workspaces/${id}/games`;
  const headers = { 'Idempotency-Key': randomUUID() };
  const initialDraft = { edition: { text: 'Tide\n  and foam' }, pictures: {} };
  const input = { title: unique('Morning'), kind: 'poem', initialDraft };
  const submit = () => owner.call<{ id: string }>('POST', base, input, headers);
  const [first, retry] = await Promise.all([submit(), submit()]);
  expect(first.status, first.text).toBe(201);
  expect(retry.status, retry.text).toBe(201);
  expect(first.json.id).toBe(retry.json.id);
  const draft = `${base}/${first.json.id}/draft`;
  const saved = await owner.get<{ revision: string }>(draft);
  expect(saved).toMatchObject({ content: initialDraft, releaseId: null });
  expect((await viewer.call('GET', draft)).status).toBe(404);
  expect((await owner.call('POST', base, { ...input, title: 'Reused' }, headers)).status).toBe(409);
  expect((await owner.get<{ revision: string }>(draft)).revision).toBe(saved.revision);
  expect((await owner.get<{ total: number }>(base)).total).toBe(1);
});

test('a newer external release blocks a conditional edition commit while the draft is unchanged', async () => {
  const owner = new Api('publisher');
  const { id } = await team('conflict', 'Concurrent changes', owner.name);
  const base = `/workspaces/${id}/games`;
  const input = { title: unique('Shore'), kind: 'poem', initialDraft: { edition: { text: 'My draft' }, pictures: {} } };
  const created = await owner.call<{ id: string }>('POST', base, input, { 'Idempotency-Key': randomUUID() });
  expect(created.status, created.text).toBe(201);
  const title = `${base}/${created.json.id}`;
  const saved = await owner.call<{ revision: string }>('GET', title + '/draft');
  const stamp = saved.headers.get('X-Ayrport-Release-Revision');
  expect(stamp).toBe('0');
  await owner.post(title + '/editions', { text: 'New version from another editor' });
  const stale = await owner.call<{ code: string }>('POST', title + '/editions', { text: 'Stale' }, {
    'If-Ayrport-Release-Revision': stamp!,
    'If-Ayrport-Draft-Revision': saved.json.revision,
  });
  expect(stale.status).toBe(409);
  expect(stale.json.code).toBe('draft-conflict');
  expect(await owner.get(title + '/releases')).toHaveLength(1);
  expect(await owner.get(title + '/draft')).toMatchObject({ revision: saved.json.revision, content: input.initialDraft });
});
