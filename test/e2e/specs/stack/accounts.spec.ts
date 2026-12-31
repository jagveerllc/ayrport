// Accounts (docs/workspaces.md): the workspace list, roles and publishing rights come from it on every check, its feed of
// lost rights takes works offline, and every failure fails closed: no publishing, no serving of a work whose right can't
// be confirmed, and no membership assumed.
import { expect, test } from '@playwright/test';
import {
  accounts, deleteAccount, emailOf, personalWorkspace, requests, setDown, setPublishing, subjectOf, team, userToken,
} from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { workFile, openSession } from '../../lib/delivery.ts';
import { ACCOUNTS, APP, RUN } from '../../lib/env.ts';
import { publishPublic, publishTo, readyWork } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';
import { literal, pauseService, psql, resumeService } from '../../lib/stack.ts';

test.describe.configure({ mode: 'serial' });

// People of this run's own: other specs give theirs more workspaces, and one of these is deleted at the end.
const newPerson = (name: string) => new Api(`${name}-${RUN}`);
const publisher = newPerson('maker');
const member = newPerson('member');
const viewer = newPerson('viewer');
const friend = newPerson('friend');
const stranger = newPerson('stranger');
const player = newPerson('player');
const anonymous = new Api();
let personalId = '';
let teamId = '';
let publicWork: StudioWork;
let teamWork: StudioWork;

/** Status and problem code of a call. */
const outcome = async (request: Promise<{ status: number; json: unknown }>) => {
  const r = await request;
  return [r.status, (r.json as { code?: string } | null)?.code ?? null];
};
const NOT_READY = [503, 'accounts-unavailable'];

test.beforeAll(async () => {
  for (const someone of [friend, stranger, player]) await personalWorkspace(someone);
  personalId = (await personalWorkspace(publisher)).id;
  teamId = (await team('crew', 'Crew', publisher.username!, { [member.username!]: 'Member', [viewer.username!]: 'Viewer' })).id;
});

test.afterAll(async () => {
  await setDown(false).catch(() => undefined);
});

test('the workspace list, roles and the studio come from Accounts', async ({ browser }) => {
  const plan = { tier: '', features: [], limits: expect.objectContaining({ retained_bytes_mb: null, monthly_delivery_mb: null }), included: true };
  const workspace = { role: 'Owner', canPublish: true, paidThrough: null, entitlements: plan };
  expect(await publisher.workspaces()).toEqual([
    { ...workspace, id: personalId, externalId: personalId, slug: publisher.username, name: 'Personal', kind: 'Personal' },
    { ...workspace, id: teamId, externalId: teamId, slug: `crew-${RUN}`, name: `Crew ${RUN}`, kind: 'Team' },
  ]);
  expect((await viewer.workspaces()).filter((w) => w.id === teamId).map((w) => [w.role, w.canPublish])).toEqual([['Viewer', false]]);
  expect((await stranger.workspaces()).map((w) => w.kind)).toEqual(['Personal']);

  const { context, page } = await signIn(browser, publisher.username!, { path: '/studio' });
  await expect(page).toHaveURL(new RegExp(`/w/${publisher.username}$`));
  await page.getByTestId('workspace-switcher').click();
  // Teams are made in the account center, which gets the app and the way back.
  const createTeam = new URL((await page.getByTestId('create-team').getAttribute('href'))!);
  expect(createTeam.origin).toBe(ACCOUNTS);
  expect(Object.fromEntries(createTeam.searchParams)).toMatchObject({ product: 'ayrport', return: `${APP}/w/${publisher.username}` });
  await page.getByTestId(`switch-crew-${RUN}`).click();
  await expect(page).toHaveURL(new RegExp(`/w/crew-${RUN}$`));
  await expect(page.getByTestId('workspace-switcher')).toContainText(`Crew ${RUN}`);
  await context.close();
});

test('with publishing granted, the publisher publishes; roles resolve live', async () => {
  publicWork = await publishPublic(publisher, await readyWork(publisher, personalId, 'accounts-public'));
  const session = await openSession(anonymous, publicWork.id);
  expect((await workFile(session.host, '/index.html', { cookie: session.cookie })).status).toBe(200);
  expect((await anonymous.catalog()).map((g) => g.id)).toContain(publicWork.id);

  teamWork = await readyWork(publisher, teamId, 'accounts-team');
  expect((await member.updateWork(teamId, teamWork.id, { description: 'Edited by a Member.' })).description).toBe('Edited by a Member.');
  expect(await outcome(viewer.call('PUT', `/workspaces/${teamId}/works/${teamWork.id}`, { title: 'x', description: 'x', audience: 'Team' }))).toEqual([
    403,
    'publisher-role-required',
  ]);
  expect((await stranger.call('GET', `/workspaces/${teamId}/works/${teamWork.id}`)).status).toBe(404);

  teamWork = await publishTo(publisher, teamWork, 'Team');
  for (const [api, status] of [[member, 200], [viewer, 200], [stranger, 404], [anonymous, 404]] as const) {
    expect((await api.details(teamWork.id)).status, api.name).toBe(status);
    expect((await api.launch(teamWork.id)).status, api.name).toBe(status);
  }
  // Membership is never cached: the Viewer leaves the Team, and the next request knows.
  const membership = `/workspaces/${teamId}/members/${viewer.username}`;
  await accounts('DELETE', membership);
  expect((await viewer.details(teamWork.id)).status).toBe(404);
  await accounts('PUT', membership, { role: 'viewer' });
  expect((await viewer.details(teamWork.id)).status).toBe(200);

  // People by email: an invitation link either way, so an editor can't tell whether an address has an account or
  // learn its subject, and nothing asks Accounts.
  teamWork = await publishTo(publisher, teamWork, 'People');
  const known = await publisher.inviteToPlay(teamId, teamWork.id, emailOf(friend).toUpperCase());
  const unknown = await publisher.inviteToPlay(teamId, teamWork.id, 'nobody@example.test');
  expect([known.status, unknown.status]).toEqual([201, 201]);
  expect(Object.keys(known.json).sort()).toEqual(Object.keys(unknown.json).sort());
  expect(known.text).not.toContain(await subjectOf(friend.username!));
  expect((await friend.details(teamWork.id)).status).toBe(404);
  expect((await friend.acceptShare(known.json.id, known.json.token)).status).toBe(200);
  expect((await friend.details(teamWork.id)).status).toBe(200);
  expect((await viewer.details(teamWork.id)).status).toBe(404);
});

test('without the right to publish: no new games or uploads, and its games are not served', async () => {
  const session = await openSession(anonymous, publicWork.id);
  await setPublishing(personalId, false);
  expect((await publisher.workspaces()).find((w) => w.id === personalId)?.canPublish).toBe(false);
  expect(await outcome(publisher.call('POST', `/workspaces/${personalId}/works`, { slug: `accounts-late-${RUN}`, title: 'Late', description: '' }))).toEqual([
    402,
    'publishing-plan-required',
  ]);
  expect(await outcome(publisher.call('POST', `/workspaces/${personalId}/works/${publicWork.id}/uploads`, Buffer.from('PK'), { 'Ayrport-Release-Schema': '3' }))).toEqual([
    402,
    'publishing-plan-required',
  ]);
  expect((await anonymous.details(publicWork.id)).status).toBe(404);
  expect((await anonymous.launch(publicWork.id)).status).toBe(404);
  expect((await anonymous.catalog()).map((g) => g.id)).not.toContain(publicWork.id);
  expect((await workFile(session.host, '/index.html', { cookie: session.cookie })).status).toBe(404);

  // The loss also takes the work offline (the feed is read every 10 seconds). When the right is back, the work stays
  // offline until its publisher publishes it again.
  await expect.poll(() => psql(`select "IsPublished" from "Works" where "Id" = ${literal(publicWork.id)}`), { timeout: 30_000 }).toBe('f');
  await setPublishing(personalId, true);
  expect((await publisher.workspaces()).find((w) => w.id === personalId)?.canPublish).toBe(true);
  expect((await anonymous.details(publicWork.id)).status).toBe(404);
  await publisher.setPublished(personalId, publicWork.id, true);
  expect((await anonymous.details(publicWork.id)).status).toBe(200);
});

test('fail closed while Accounts answers 503: no publishing, no serving, no assumed membership', async () => {
  const session = await openSession(anonymous, publicWork.id);
  await setDown(true);
  try {
    expect(await outcome(publisher.call('GET', '/workspaces'))).toEqual(NOT_READY);
    expect(await outcome(publisher.call('POST', `/workspaces/${personalId}/works`, { slug: `accounts-down-${RUN}`, title: 'Down', description: '' }))).toEqual(NOT_READY);
    expect(await outcome(publisher.call('POST', `/workspaces/${personalId}/works/${publicWork.id}/uploads`, Buffer.from('PK'), { 'Ayrport-Release-Schema': '3' }))).toEqual(NOT_READY);
    expect(await outcome(publisher.call('PUT', `/workspaces/${teamId}/works/${teamWork.id}/publication`, { published: false }))).toEqual(NOT_READY);
    expect(await outcome(publisher.call('GET', `/workspaces/${teamId}/works/${teamWork.id}`))).toEqual(NOT_READY);
    expect(await outcome(publisher.call('GET', `/workspaces/${teamId}/works`))).toEqual(NOT_READY);
    // Serving: a public work is not served, to anyone, while its publisher's right can't be confirmed.
    expect(await outcome(anonymous.details(publicWork.id))).toEqual(NOT_READY);
    expect(await outcome(anonymous.launch(publicWork.id))).toEqual(NOT_READY);
    expect(await outcome(anonymous.call('GET', '/works'))).toEqual(NOT_READY);
    expect((await workFile(session.host, '/index.html', { cookie: session.cookie })).status).toBe(503);
    // Membership: nobody is assumed to be a member, or a named person.
    expect(await outcome(member.details(teamWork.id))).toEqual(NOT_READY);
    expect(await outcome(friend.details(teamWork.id))).toEqual(NOT_READY);
    // What doesn't depend on Accounts still works, such as a person's own saves.
    expect((await player.call('GET', '/me/saves')).status).toBe(200);
  } finally {
    await setDown(false);
  }
  expect((await anonymous.details(publicWork.id)).status).toBe(200);
});

test('sharing by email never looks an address up, and every question names the app', async () => {
  const asked = (await requests())
    .map((request) => ({ ...request, path: request.path.split('?')[0]! }))
    .filter((request) => request.path.startsWith('/v1/entitlements/'));
  expect(new Set(asked.map((request) => request.path))).toEqual(
    new Set(['/v1/entitlements/workspaces', '/v1/entitlements/availability', '/v1/entitlements/resolve', '/v1/entitlements/events'])
  );
  for (const request of asked.filter((r) => r.method === 'POST')) expect(request.body?.['product'], request.path).toBe('ayrport');
});

test('fail closed while Accounts does not answer', async () => {
  // Their tokens are good for longer than this takes.
  for (const someone of [publisher, viewer, player]) await someone.workspaces();
  pauseService('accounts');
  try {
    const refused = await Promise.all([
      outcome(publisher.call('GET', '/workspaces')),
      outcome(anonymous.details(publicWork.id)),
      outcome(anonymous.launch(publicWork.id)),
      outcome(viewer.details(teamWork.id)),
      outcome(publisher.call('POST', `/workspaces/${teamId}/works`, { slug: `gone-${RUN}`, title: 'Gone', description: '' })),
    ]);
    expect(refused).toEqual(refused.map(() => NOT_READY));
    expect((await player.call('GET', '/me/saves')).status).toBe(200);
  } finally {
    resumeService('accounts');
  }
  expect((await anonymous.details(publicWork.id)).status).toBe(200);
});

test('an account that was deleted is refused at once, then erased', async () => {
  const subject = await subjectOf(stranger.username!);
  const token = await userToken(stranger.username!);
  const saves = () => anonymous.call('GET', '/me/saves', undefined, { Authorization: `Bearer ${token}` });
  expect((await saves()).status).toBe(200);
  await deleteAccount(stranger.username!);
  // The feed is read every 30 seconds. From then on the person's token is refused, though it is still valid, and their
  // data is erased a minute later, when every request that began before has ended.
  await expect.poll(() => outcome(saves()), { timeout: 60_000, intervals: [1000] }).toEqual([403, 'account-deleted']);
  const erased = `SELECT count(*) FROM "DeletedAccounts" WHERE "Subject" = ${literal(subject)} AND "ErasedAt" IS NOT NULL`;
  await expect.poll(() => psql(erased), { timeout: 120_000, intervals: [2000] }).toBe('1');
  expect((await player.call('GET', '/me/saves')).status).toBe(200);
});
