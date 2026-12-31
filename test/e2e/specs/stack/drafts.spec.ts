// What the server promises about a title's draft while several people, or several tabs, work on it.
import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { team } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { sampleZip, unique } from '../../lib/works.ts';

const project = (text: string) => ({ kit: 'artifact-v1', recipe: 'static-v1', files: [{ path: 'index.html', text }] });

test('a request to create that is sent twice makes one title, with a draft that only its editors see', async () => {
  const owner = new Api('publisher');
  const viewer = new Api('viewer');
  const { id } = await team('start', 'Starting', owner.name, { viewer: 'Viewer' });
  const base = `/workspaces/${id}/works`;
  const headers = { 'Idempotency-Key': randomUUID() };
  const input = { title: unique('Morning'), initialDraft: project('<p>Tide\n  and foam</p>') };
  const submit = () => owner.call<{ id: string }>('POST', base, input, headers);
  const [first, retry] = await Promise.all([submit(), submit()]);
  expect(first.status, first.text).toBe(201);
  expect(retry.status, retry.text).toBe(201);
  expect(retry.json.id).toBe(first.json.id);

  const draft = `${base}/${first.json.id}/draft`;
  const saved = await owner.get<{ revision: string }>(draft);
  expect(saved).toMatchObject({ content: input.initialDraft, releaseId: null });
  expect((await viewer.call('GET', draft)).status).toBe(404);

  expect((await owner.call('POST', base, { ...input, title: 'Another' }, headers)).status).toBe(409);
  expect((await owner.get<{ revision: string }>(draft)).revision).toBe(saved.revision);
  expect((await owner.get<{ total: number }>(base)).total).toBe(1);
});

test('a version from elsewhere stops one that was made without it, and leaves the draft alone', async () => {
  const owner = new Api('publisher');
  const { id } = await team('conflict', 'Concurrent versions', owner.name);
  const base = `/workspaces/${id}/works`;
  const initialDraft = project('<p>My draft</p>');
  const created = await owner.ok<{ id: string }>('POST', base, { title: unique('Shore'), initialDraft },
    { 'Idempotency-Key': randomUUID() });
  const title = `${base}/${created.id}`;
  const saved = await owner.get<{ revision: string; releaseRevision: string }>(title + '/draft');
  expect(saved.releaseRevision).toBe('0');
  expect((await owner.upload(id, created.id, sampleZip())).status).toBe('Ready');

  const stale = await owner.call('POST', title + '/uploads', sampleZip(), {
    'Ayrport-Release-Schema': '3',
    'Ayrport-Project-Mode': 'full',
    'If-Ayrport-Build': randomUUID(),
    'If-Ayrport-Draft-Revision': saved.revision,
    'If-Ayrport-Release-Revision': saved.releaseRevision,
  });
  expect(stale).toMatchObject({ status: 409, json: { code: 'draft-conflict' } });
  expect(await owner.releases(id, created.id)).toHaveLength(1);
  expect(await owner.get(title + '/draft')).toMatchObject({ revision: saved.revision, content: initialDraft });
});
