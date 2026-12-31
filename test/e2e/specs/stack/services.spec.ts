// Work services over the bridge and the app's WebSocket (docs/game-services.md): one signed-in player invites another
// into a room with a link, they exchange durable messages and live events and submit scores to one leaderboard, and a
// player whose access is revoked mid-session loses the live connection and every further call while the other plays on.
import { expect, test, type FrameLocator, type Page } from '@playwright/test';
import { subjectOf } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { publishingWorkspace, publishTo, readyWork, shareWith } from '../../lib/works.ts';
import { spend } from '../../lib/pace.ts';
import { catchRocket, play, serviceAction, serviceStatus } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';

const publisher = new Api('publisher');
let work: StudioWork;
let friendSubject = '';
let friendShare = '';

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  work = await readyWork(publisher, workspaceId, 'services');
  await publisher.ok('PUT', `/workspaces/${workspaceId}/works/${work.id}/boards/rockets`,
    { title: 'Rockets', order: 'descending', format: 'integer' });
  // People audience: exactly these two players, so one of them can lose access mid-session.
  work = await publishTo(publisher, work, 'People');
  friendSubject = await subjectOf('friend');
  await shareWith(publisher, work, new Api('player'));
  friendShare = await shareWith(publisher, work, new Api('friend'));
});

const events = (frame: FrameLocator) => frame.locator('#events');

async function connect(frame: FrameLocator): Promise<void> {
  await spend('socket');
  expect(await serviceAction(frame, '#connect')).toBe('Ready.');
  await expect(events(frame)).toContainText('"connected":true');
}

test('two players share a room: durable messages, live events both ways, scores, and access revoked mid-session', async ({ browser }) => {
  const players: Page[] = [];
  const contexts = [];
  for (const username of ['player', 'friend']) {
    const session = await signIn(browser, username);
    contexts.push(session.context);
    players.push(session.page);
  }
  const a = await play(players[0]!, work.id);
  await expect(serviceStatus(a)).toContainText('Ayrport connected.');

  // A room by its unguessable id: the first player creates it and sends the link that Ayrport's dialog copies.
  expect(await serviceAction(a, '#create-room')).toBe('Ready.');
  const roomId = await a.locator('#room').inputValue();
  expect(roomId).toMatch(/^[0-9a-f-]{36}$/);
  await contexts[0]!.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: APP });
  expect(await serviceAction(a, '#invite')).toBe('Ready.');
  const invitation = players[0]!.getByRole('dialog', { name: 'Invite a friend' });
  await invitation.getByRole('button', { name: 'Share link' }).click();
  await expect(invitation).toContainText('Link copied');
  const copied = await players[0]!.evaluate(() => navigator.clipboard.readText());
  expect(copied).toBe(`Play ${work.title} with me: ${APP}/artifacts/${work.id}/open?room=${roomId}`);
  await invitation.getByRole('button', { name: 'Back to game' }).click();
  await expect(invitation).toBeHidden();

  // The second opens it, and the work joins the room by itself.
  const b = await play(players[1]!, work.id, { link: copied.slice(copied.indexOf(APP)) });
  await expect(b.locator('#room')).toHaveValue(roomId);
  await expect(events(b)).toContainText('"players"');
  const joined = JSON.parse((await events(b).textContent())!.split('\n')[0]!) as { players: { playerId: string }[] };
  expect(joined.players).toHaveLength(2);
  const [first, second] = joined.players.map((p) => p.playerId);
  expect(first).not.toBe(second);

  // Durable turns: what one sends, the other reads.
  await catchRocket(a, 2);
  expect(await serviceAction(a, '#send-move')).toBe('Ready.');
  expect(await serviceAction(b, '#read-room')).toBe('Ready.');
  await expect(events(b)).toContainText('"data":{"kind":"turn","launches":2}');

  // Live events over the app's WebSocket, both ways. Each player's catches reach the other.
  await connect(a);
  await connect(b);
  await a.locator('#rocket').click();
  await expect(events(b)).toContainText('"data":{"kind":"catch","launches":3}');
  await b.locator('#rocket').click();
  await expect(events(a)).toContainText('"data":{"kind":"catch","launches":1}');

  // Best scores on one leaderboard, by work-scoped player ids; no account subject reaches the work.
  expect(await serviceAction(a, '#submit-score')).toBe('Ready.');
  expect(await serviceAction(b, '#submit-score')).toBe('Ready.');
  expect(await serviceAction(b, '#leaderboard')).toBe('Ready.');
  const board = JSON.parse((await b.locator('#scores').textContent())!) as { entries: { playerId: string; score: number }[] };
  expect(board.entries.map((e) => e.score)).toEqual([3, 1]);
  expect(new Set(board.entries.map((e) => e.playerId))).toEqual(new Set([first, second]));
  expect(await b.locator('body').textContent()).not.toContain(friendSubject);

  // The publisher removes the second player. A live socket rechecks access at most every 5 seconds
  // (WorkRealtimeRelay.MembershipRecheck, docs/contracts.md), so after that the next live event is not delivered to
  // them: their connection ends and every call they make is refused, while the first player plays on.
  await publisher.unshare(work.workspaceId, work.id, friendShare);
  await players[0]!.waitForTimeout(6_000);
  await a.locator('#rocket').click();
  await expect(events(a)).toContainText('"data":{"kind":"catch","launches":4}');
  await expect(serviceStatus(b)).toHaveText('Live connection ended. Rejoin the room and connect again.', { timeout: 30_000 });
  await expect(events(b)).not.toContainText('"launches":4');
  expect(await serviceAction(b, '#read-room')).toBe('not-found: Game unavailable.');
  expect(await serviceAction(b, '#submit-score')).toBe('not-found: Game unavailable.');
  await spend('socket');
  expect(await serviceAction(b, '#connect')).toBe('not-found: Game unavailable.');
  expect(await serviceAction(a, '#read-room')).toBe('Ready.');
  await expect(serviceStatus(a)).toHaveText('Ready.');
  for (const context of contexts) await context.close();
});
