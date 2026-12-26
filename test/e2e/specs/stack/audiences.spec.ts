// Audiences (docs/workspaces.md, "Who can play a game"; docs/media.md, "Who can see media"): one game of a Team
// workspace, set to Private, People, Team, Unlisted and Public in turn. For each, who sees its details, its media and can launch
// it: the workspace's Owner, a Member and a Viewer, a named person, an unrelated person and an anonymous visitor.
// Everything refused is a non-disclosing 404.
import { expect, test } from '@playwright/test';
import { emailOf, subjectOf, team } from '../../lib/accounts.ts';
import { Api, type StudioGame } from '../../lib/api.ts';
import { publishPublic, readyGame, shareWith } from '../../lib/games.ts';
import { screenshot } from '../../lib/images.ts';
import { spend } from '../../lib/pace.ts';
import { expectUnplayable, gameFrame, play } from '../../lib/player.ts';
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
let game: StudioGame;
let mediaId = '';

/**
 * Who may see the game's details and its screenshot's bytes, and launch it (preview: its private preview). The bytes
 * of an Unlisted game stay private even when anyone with the link may play it.
 */
async function expectAccess(allowed: Actor[], { preview = false, publicMedia = false }: { preview?: boolean; publicMedia?: boolean } = {}): Promise<void> {
  const seen: Record<string, [number, number, number]> = {};
  const expected: Record<string, [number, number, number]> = {};
  const caching = new Set<string>();
  for (const [name, api] of Object.entries(actors)) {
    const media = await api.call('GET', `/games/${game.id}/media/${mediaId}/thumb${preview ? '?preview=true' : ''}`);
    if (media.status === 200) caching.add(`${media.headers.get('cache-control')} ${media.headers.get('cross-origin-resource-policy')}`);
    seen[name] = [(await api.details(game.id, preview)).status, media.status, (await api.launch(game.id, preview)).status];
    expected[name] = allowed.includes(name as Actor) ? [200, 200, 200] : [404, 404, 404];
  }
  expect(seen, preview ? 'private preview' : 'play').toEqual(expected);
  for (const value of caching) expect(value).toMatch(publicMedia ? /^public, max-age=(29\d|300) null$/ : /^private, no-store same-origin$/);
}

test.beforeAll(async () => {
  const crew = await team('audience-crew', 'Audience crew', 'publisher', { member: 'Member', viewer: 'Viewer' });
  teamId = crew.id;
  teamSlug = crew.slug;
  game = await readyGame(owner, teamId, 'audiences');
  const shot = await owner.media(teamId, game.id, { file: screenshot(), kind: 'screenshot', altText: 'A rocket over a blue sky' });
  expect(shot.status).toBe('Ready');
  mediaId = shot.id;
  game = await owner.game(teamId, game.id);
});

test('in a team, the Owner and Members edit and publish; a Viewer and outsiders cannot', async () => {
  const roles = async (api: Api) => (await api.workspaces()).find((w) => w.id === teamId);
  expect(await roles(owner)).toMatchObject({ kind: 'Team', role: 'Owner', canPublish: true });
  expect(await roles(actors.member)).toMatchObject({ role: 'Member', canPublish: true });
  expect(await roles(actors.viewer)).toMatchObject({ role: 'Viewer', canPublish: false });
  expect(await roles(actors.stranger)).toBeUndefined();

  const studio = `/workspaces/${teamId}/games`;
  expect((await actors.member.get<{ items: StudioGame[] }>(studio)).items.map((g) => g.id)).toContain(game.id);
  expect((await actors.member.updateGame(teamId, game.id, { description: 'Edited by a Member.' })).description).toBe('Edited by a Member.');
  const viewerEdit = await actors.viewer.call<{ code: string }>('PUT', `${studio}/${game.id}`, { title: 'x', description: 'x', audience: 'Private' });
  expect([viewerEdit.status, viewerEdit.json.code]).toEqual([403, 'publisher-role-required']);
  expect((await actors.viewer.call('GET', studio)).status).toBe(404);
  expect((await actors.viewer.call('GET', `${studio}/${game.id}`)).status).toBe(404);
  expect((await actors.viewer.call('POST', `${studio}/${game.id}/uploads`, Buffer.from('PK'))).status).toBe(403);
  for (const outsider of [actors.named, actors.stranger]) {
    expect((await outsider.call('GET', studio)).status).toBe(404);
    expect((await outsider.call('PUT', `${studio}/${game.id}`, { title: 'x', description: 'x', audience: 'Public' })).status).toBe(404);
  }
});

test('Private: nobody plays it, and only the workspace’s editors preview it', async () => {
  expect(game.audience).toBe('Private');
  const publish = await owner.call<{ code: string }>('PUT', `/workspaces/${teamId}/games/${game.id}/publication`, { published: true });
  expect([publish.status, publish.json.code]).toEqual([400, 'audience-required']);
  await expectAccess([]);
  await expectAccess(['owner', 'member'], { preview: true });
});

test('People: the named people and the workspace’s editors, nobody else', async ({ browser }) => {
  // The publisher shares with player by email in the studio, which makes an invitation link that player accepts, and
  // with friend the same way through the API.
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/games/${game.id}` });
  await studio.page.locator('#audience').selectOption('People');
  await studio.page.getByRole('button', { name: 'Save details' }).click();
  await studio.page.locator('#person').fill(emailOf(player));
  await studio.page.getByRole('button', { name: 'Invite', exact: true }).click();
  const link = new URL(await studio.page.getByTestId('share-link-value').inputValue());
  await expect(studio.page.getByTestId('share-invitations').getByRole('listitem').filter({ hasText: emailOf(player) })).toBeVisible();
  await studio.page.getByRole('button', { name: 'Publish game' }).click();
  await expect(studio.page.getByRole('button', { name: 'Take game offline' })).toBeVisible();
  await studio.context.close();
  const accepted = await player.acceptShare(link.pathname.split('/').pop()!, new URLSearchParams(link.hash.slice(1)).get('token'));
  expect(accepted.status, accepted.text).toBe(200);
  await shareWith(owner, game, actors.named);
  // An address without an account gets exactly what one with an account gets: an invitation link.
  const unknown = await owner.inviteToPlay(teamId, game.id, 'nobody@example.test');
  expect(unknown.status).toBe(201);

  await expectAccess(['owner', 'member', 'named']);
  expect((await player.details(game.id)).status).toBe(200);

  const named = await signIn(browser, 'player');
  await play(named.page, game.id);
  await named.context.close();
  const stranger = await signIn(browser, 'stranger', { path: `/games/${game.id}` });
  await expect(stranger.page.getByRole('heading', { name: 'This title is unavailable' })).toBeVisible();
  await expectUnplayable(stranger.page, game.id);
  await stranger.context.close();
  const guest = await visitor(browser, `/games/${game.id}`);
  await expect(guest.page.getByRole('button', { name: 'Sign in to check access' })).toBeVisible();
  await guest.context.close();

  // A grant past its expiry no longer counts.
  psql(`update "GamePlayGrants" set "ExpiresAt" = now() - interval '1 second' where "GameId" = ${literal(game.id)} and "Subject" = ${literal(await subjectOf('friend'))}`);
  expect((await actors.named.details(game.id)).status).toBe(404);
});

test('Team: every member of the workspace, Viewers included, and nobody else', async ({ browser }) => {
  game = await owner.updateGame(teamId, game.id, { audience: 'Team' });
  expect(game.isPublished, 'leaving People keeps the game published').toBe(true);
  await expectAccess(['owner', 'member', 'viewer']);
  expect((await player.details(game.id)).status, 'a named person of the People audience').toBe(404);
  const viewer = await signIn(browser, 'viewer');
  await play(viewer.page, game.id);
  await viewer.context.close();
});

test('Unlisted: anyone with the link, signed in or not, and it is in no list', async ({ browser }) => {
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/games/${game.id}` });
  await studio.page.locator('#audience').selectOption('Unlisted');
  await studio.page.getByRole('button', { name: 'Save details' }).click();
  await expect(studio.page.getByRole('alertdialog')).toContainText('Publish again to let anyone with the link play.');
  await studio.page.getByRole('button', { name: 'Save and change access' }).click();
  await studio.page.getByRole('button', { name: 'Publish game' }).click();
  await expect(studio.page.getByRole('button', { name: 'Take game offline' })).toBeVisible();
  await studio.context.close();

  await expectAccess(['owner', 'member', 'viewer', 'named', 'stranger', 'anonymous'], { publicMedia: false });
  expect((await actors.anonymous.catalog()).map((g) => g.id)).not.toContain(game.id);
  const guest = await visitor(browser);
  await play(guest.page, game.id);
  await guest.context.close();
  game = await owner.game(teamId, game.id);
});

test('Public access for signed-in and anonymous players only after the creator publishes', async ({ browser }) => {
  game = await owner.updateGame(teamId, game.id, { audience: 'Public' });
  expect(game.isPublished, 'choosing Public takes the game offline until the creator publishes').toBe(false);
  await expectAccess([]);
  game = await publishPublic(owner, game);
  await expectAccess(['owner', 'member', 'viewer', 'named', 'stranger', 'anonymous'], { publicMedia: true });
  expect((await actors.anonymous.catalog()).map((g) => g.id)).toContain(game.id);
  const guest = await visitor(browser);
  await play(guest.page, game.id);
  await guest.context.close();
  // The private preview stays the editors'.
  await expectAccess(['owner', 'member'], { preview: true });
});

test('Mature themes: the catalog lists the game on request, and its page opens after its content notes', async ({ browser }) => {
  const studio = await signIn(browser, 'publisher', { path: `/w/${teamSlug}/games/${game.id}` });
  await studio.page.getByLabel('Audience suitability').selectOption('Mature themes');
  await expect(studio.page.getByRole('button', { name: 'Save details' })).toBeDisabled();
  await studio.page.getByLabel('Content notes').fill('Rockets are lost.');
  await studio.page.getByLabel('Support link (optional)').fill('https://ko-fi.com/rockets');
  await studio.page.getByRole('button', { name: 'Save details' }).click();
  await expect(studio.page.getByText('Game details saved.')).toBeVisible();
  await studio.context.close();
  expect((await actors.stranger.launch(game.id)).status, 'a launch without the choice to see it').toBe(404);

  const guest = await visitor(browser, `/games?q=${encodeURIComponent(game.title)}`);
  const mature = guest.page.getByLabel('Include titles with mature themes');
  const listed = guest.page.getByRole('link', { name: game.title, exact: true });
  await guest.page.getByRole('button', { name: 'Filters' }).click();
  await mature.check();
  await expect(listed).toBeVisible();
  await mature.uncheck();
  await expect(listed).toHaveCount(0);
  await mature.check();
  await listed.click();
  await expect(guest.page.getByText('Rockets are lost.')).toBeVisible();
  await expect(guest.page.getByRole('link', { name: 'Play', exact: true })).toHaveCount(0);
  await guest.page.getByRole('button', { name: 'Show this game' }).click();
  await expect(guest.page.getByRole('link', { name: 'Play', exact: true })).toBeVisible();
  await expect(guest.page.getByRole('link', { name: 'Support the creator on ko-fi.com' }))
    .toHaveAttribute('href', 'https://ko-fi.com/rockets');
  await play(guest.page, game.id);
  await guest.context.close();

  // Another visitor who follows a link to the player meets the notes there.
  await spend('launch', 2);
  const other = await visitor(browser, `/games/${game.id}/play`);
  await other.page.getByRole('button', { name: 'Show this game' }).click();
  await expect(gameFrame(other.page).locator('#rocket')).toBeVisible({ timeout: 30_000 });
  await other.context.close();
});
