// Audiences (docs/workspaces.md, "Who can play a work"; docs/media.md, "Who can see media"): one work of a Team
// workspace, set to Private, People, Team, Unlisted and Public in turn. For each, who sees its details, its media and can launch
// it: the workspace's Owner, a Member and a Viewer, a named person, an unrelated person and an anonymous visitor.
// Everything refused is a non-disclosing 404.
import { expect, test } from '@playwright/test';
import { emailOf, subjectOf, team } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { readyWork, shareWith } from '../../lib/works.ts';
import { screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { expectUnplayable, workFrame, play } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';
import { literal, psql } from '../../lib/stack.ts';

test.describe.configure({ mode: 'serial' });

const player = new Api('player');
const actors = {
  owner: new Api('publisher'),
  member: new Api('member'),
  viewer: new Api('viewer'),
  named: new Api('friend'),
  stranger: new Api('stranger'),
  anonymous: new Api(),
};
type Actor = keyof typeof actors;
const owner = actors.owner;
let teamId = '';
let teamSlug = '';
let work: StudioWork;
let mediaId = '';

/**
 * Who may see the work's details and its screenshot's bytes, and launch it (preview: its private preview). The bytes
 * of an Unlisted work stay private even when anyone with the link may play it.
 */
async function expectAccess(allowed: Actor[], { preview = false, publicMedia = false }: { preview?: boolean; publicMedia?: boolean } = {}): Promise<void> {
  const seen: Record<string, [number, number, number]> = {};
  const expected: Record<string, [number, number, number]> = {};
  const caching = new Set<string>();
  for (const [name, api] of Object.entries(actors)) {
    const media = await api.call('GET', `/works/${work.id}/media/${mediaId}/thumb${preview ? '?preview=true' : ''}`);
    if (media.status === 200) caching.add(`${media.headers.get('cache-control')} ${media.headers.get('cross-origin-resource-policy')}`);
    seen[name] = [(await api.details(work.id, preview)).status, media.status, (await api.launch(work.id, preview)).status];
    expected[name] = allowed.includes(name as Actor) ? [200, 200, 200] : [404, 404, 404];
  }
  expect(seen, preview ? 'private preview' : 'play').toEqual(expected);
  for (const value of caching) expect(value).toMatch(publicMedia ? /^public, max-age=(29\d|300) null$/ : /^private, no-store same-origin$/);
}

test.beforeAll(async () => {
  const crew = await team('audience-crew', 'Audience crew', 'publisher', { member: 'Member', viewer: 'Viewer' });
  teamId = crew.id;
  teamSlug = crew.slug;
  work = await readyWork(owner, teamId, 'audiences');
  const shot = await owner.media(teamId, work.id, { file: screenshot(), kind: 'screenshot', altText: 'A rocket over a blue sky' });
  expect(shot.status).toBe('Ready');
  mediaId = shot.id;
  work = await owner.work(teamId, work.id);
});

test('in a team, the Owner and Members edit and publish; a Viewer and outsiders cannot', async () => {
  const roles = async (api: Api) => (await api.workspaces()).find((w) => w.id === teamId);
  expect(await roles(owner)).toMatchObject({ kind: 'Team', role: 'Owner', canPublish: true });
  expect(await roles(actors.member)).toMatchObject({ role: 'Member', canPublish: true });
  expect(await roles(actors.viewer)).toMatchObject({ role: 'Viewer', canPublish: false });
  expect(await roles(actors.stranger)).toBeUndefined();

  const studio = `/workspaces/${teamId}/works`;
  expect((await actors.member.get<{ items: StudioWork[] }>(studio)).items.map((g) => g.id)).toContain(work.id);
  expect((await actors.member.updateWork(teamId, work.id, { description: 'Edited by a Member.' })).description).toBe('Edited by a Member.');
  const viewerEdit = await actors.viewer.call<{ code: string }>('PUT', `${studio}/${work.id}`, { title: 'x', description: 'x', audience: 'Private' });
  expect([viewerEdit.status, viewerEdit.json.code]).toEqual([403, 'publisher-role-required']);
  expect((await actors.viewer.call('GET', studio)).status).toBe(404);
  expect((await actors.viewer.call('GET', `${studio}/${work.id}`)).status).toBe(404);
  expect((await actors.viewer.call('POST', `${studio}/${work.id}/uploads`, Buffer.from('PK'), { 'Ayrport-Release-Schema': '3' })).status).toBe(403);
  for (const outsider of [actors.named, actors.stranger]) {
    expect((await outsider.call('GET', studio)).status).toBe(404);
    expect((await outsider.call('PUT', `${studio}/${work.id}`, { title: 'x', description: 'x', audience: 'Public' })).status).toBe(404);
  }
});

test('Private: nobody plays it, and only the workspace’s editors preview it', async () => {
  expect(work.audience).toBe('Private');
  const publish = await owner.call<{ code: string }>('PUT', `/workspaces/${teamId}/works/${work.id}/publication`, { published: true });
  expect([publish.status, publish.json.code]).toEqual([400, 'audience-required']);
  await expectAccess([]);
  await expectAccess(['owner', 'member'], { preview: true });
});

test('People: the named people and the workspace’s editors, nobody else', async ({ browser }) => {
  // The publisher shares with player by email in the studio, which makes an invitation link that player accepts, and
  // with friend the same way through the API.
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/works/${work.id}` });
  await studio.page.locator('#who').selectOption('People');
  await studio.page.getByRole('button', { name: 'Save', exact: true }).click();
  await studio.page.locator('#person').fill(emailOf(player));
  await studio.page.getByRole('button', { name: 'Invite', exact: true }).click();
  const link = new URL(await studio.page.getByTestId('share-link-value').inputValue());
  await expect(studio.page.getByTestId('share-invitations').getByRole('listitem').filter({ hasText: emailOf(player) })).toBeVisible();
  await studio.page.getByRole('button', { name: 'Publish artifact' }).click();
  await expect(studio.page.getByRole('button', { name: 'Take artifact offline' })).toBeVisible();
  await studio.context.close();
  const accepted = await player.acceptShare(link.pathname.split('/').pop()!, new URLSearchParams(link.hash.slice(1)).get('token'));
  expect(accepted.status, accepted.text).toBe(200);
  await shareWith(owner, work, actors.named);
  // An address without an account gets exactly what one with an account gets: an invitation link.
  const unknown = await owner.inviteToPlay(teamId, work.id, 'nobody@example.test');
  expect(unknown.status).toBe(201);

  await expectAccess(['owner', 'member', 'named']);
  expect((await player.details(work.id)).status).toBe(200);

  const named = await signIn(browser, 'player');
  await play(named.page, work.id);
  await named.context.close();
  const stranger = await signIn(browser, 'stranger', { path: `/artifacts/${work.id}` });
  await expect(stranger.page.getByRole('heading', { name: 'This title is unavailable' })).toBeVisible();
  await expectUnplayable(stranger.page, work.id);
  await stranger.context.close();
  const guest = await visitor(browser, `/artifacts/${work.id}`);
  await expect(guest.page.getByRole('button', { name: 'Sign in to check access' })).toBeVisible();
  await guest.context.close();

  // A grant past its expiry no longer counts.
  psql(`update "WorkPlayGrants" set "ExpiresAt" = now() - interval '1 second' where "WorkId" = ${literal(work.id)} and "Subject" = ${literal(await subjectOf('friend'))}`);
  expect((await actors.named.details(work.id)).status).toBe(404);
});

test('Team: every member of the workspace, Viewers included, and nobody else', async ({ browser }) => {
  work = await owner.updateWork(teamId, work.id, { audience: 'Team' });
  expect(work.isPublished, 'leaving People keeps the game published').toBe(true);
  await expectAccess(['owner', 'member', 'viewer']);
  expect((await player.details(work.id)).status, 'a named person of the People audience').toBe(404);
  const viewer = await signIn(browser, 'viewer');
  await play(viewer.page, work.id);
  await viewer.context.close();
});

test('Unlisted: anyone with the link, signed in or not, and it is in no list', async ({ browser }) => {
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/works/${work.id}` });
  await studio.page.locator('#who').selectOption('Unlisted');
  await studio.page.getByRole('button', { name: 'Update live listing' }).click();
  await expect(studio.page.getByRole('alertdialog')).toContainText('Anyone with the link can open it.');
  await studio.page.getByRole('button', { name: 'Save and change it' }).click();
  await expect(studio.page.getByRole('button', { name: 'Take artifact offline' })).toBeVisible();
  await studio.context.close();

  await expectAccess(['owner', 'member', 'viewer', 'named', 'stranger', 'anonymous'], { publicMedia: false });
  expect((await actors.anonymous.catalog()).map((g) => g.id)).not.toContain(work.id);
  const guest = await visitor(browser);
  await play(guest.page, work.id);
  await guest.context.close();
  work = await owner.work(teamId, work.id);
});

test('Public access for everyone at once, and the game stays live', async ({ browser }) => {
  work = await owner.updateWork(teamId, work.id, { audience: 'Public' });
  expect(work.isPublished, 'opening a live game to more people keeps it live').toBe(true);
  await expectAccess(['owner', 'member', 'viewer', 'named', 'stranger', 'anonymous'], { publicMedia: true });
  expect((await actors.anonymous.catalog()).map((g) => g.id)).toContain(work.id);
  const guest = await visitor(browser);
  await play(guest.page, work.id);
  await guest.context.close();
  // The private preview stays the editors'.
  await expectAccess(['owner', 'member'], { preview: true });
});

test('Mature themes: the catalog lists the game on request, and its page opens after its content notes', async ({ browser }) => {
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/works/${work.id}` });
  await studio.page.getByLabel('Audience suitability').selectOption('Mature themes');
  await expect(studio.page.getByRole('button', { name: 'Update live listing' })).toBeDisabled();
  await studio.page.getByLabel('Content notes').fill('Rockets are lost.');
  await studio.page.getByTestId('more-details').locator('summary').click();
  await studio.page.getByLabel('Support link').fill('https://ko-fi.com/rockets');
  await studio.page.getByRole('button', { name: 'Update live listing' }).click();
  await expect(studio.page.getByText('Saved.', { exact: true })).toBeVisible();
  await studio.context.close();
  expect((await actors.stranger.launch(work.id)).status, 'a launch without the choice to see it').toBe(404);

  const guest = await visitor(browser, `/artifacts?q=${encodeURIComponent(work.title)}`);
  const mature = guest.page.getByLabel('Include titles with mature themes');
  const listed = guest.page.getByRole('link', { name: work.title, exact: true });
  await guest.page.getByRole('button', { name: 'Filters' }).click();
  await mature.check();
  await expect(listed).toBeVisible();
  await mature.uncheck();
  await expect(listed).toHaveCount(0);
  await mature.check();
  await listed.click();
  await expect(guest.page.getByText('Rockets are lost.')).toBeVisible();
  await expect(guest.page.getByRole('link', { name: 'Play', exact: true })).toHaveCount(0);
  await guest.page.getByRole('button', { name: 'Show this artifact' }).click();
  await expect(guest.page.getByRole('link', { name: 'Play', exact: true })).toBeVisible();
  await expect(guest.page.getByRole('link', { name: 'Support the creator on ko-fi.com' }))
    .toHaveAttribute('href', 'https://ko-fi.com/rockets');
  await play(guest.page, work.id);
  await guest.context.close();

  // Another visitor who follows a link to the player meets the notes there.
  await spend('launch', 2);
  const other = await visitor(browser, `/artifacts/${work.id}/open`);
  await other.page.getByRole('button', { name: 'Show this artifact' }).click();
  await expect(workFrame(other.page).locator('#rocket')).toBeVisible({ timeout: 30_000 });
  await other.context.close();
});
