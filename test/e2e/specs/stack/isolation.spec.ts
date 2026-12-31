// Game-origin isolation (docs/contracts.md, "Game host and bridge"; CLAUDE.md, "Game isolation invariants"): every
// launch on an origin of its own, one-use tickets, host-bound sessions, no app credentials on the game origin, no API
// there, the app as the only frame ancestor, and the same checks for HEAD and Range requests.
import { expect, test, type Request } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { setPublishing, team, userToken } from '../../lib/accounts.ts';
import { Api, type StudioGame } from '../../lib/api.ts';
import { GAME_COOKIE, gameFile, gameHost, launchTicket, openSession, redeem } from '../../lib/delivery.ts';
import { APP, GAME_ROOT, HTTP_PORT } from '../../lib/env.ts';
import { raw } from '../../lib/http.ts';
import { publishingWorkspace, publishPublic, readyGame } from '../../lib/games.ts';
import { GAME_FRAME, gameFrameOf, play } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';
import { literal, psql } from '../../lib/stack.ts';

const publisher = new Api('publisher');
const anonymous = new Api();
let game: StudioGame;

/** The launch row's id (a UUID) for a g-l label's 32 hex digits. */
const launchUuid = (hex: string) => `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  game = await publishPublic(publisher, await readyGame(publisher, workspaceId, 'isolation'));
});

test('every launch gets an origin of its own, and the ticket travels only in the fragment', async () => {
  const first = await anonymous.launch(game.id);
  const second = await anonymous.launch(game.id);
  expect(first.status).toBe(200);
  expect(first.headers.get('cache-control')).toBe('no-store');
  const origin = new RegExp(`^http://g-l[0-9a-f]{32}\\.${GAME_ROOT.replace(/\./g, '\\.')}:${HTTP_PORT}$`);
  expect(first.json.contentOrigin).toMatch(origin);
  expect(second.json.contentOrigin).toMatch(origin);
  expect(second.json.contentOrigin).not.toBe(first.json.contentOrigin);
  const url = new URL(first.json.embedUrl);
  expect(url.origin).toBe(first.json.contentOrigin);
  expect(url.pathname).toBe('/__launch');
  expect(url.search).toBe('');
  expect(url.hash).toMatch(/^#ticket=[A-Za-z0-9_-]{43}$/);
  expect(first.json.canSave).toBe(false);
});

test('a ticket redeems once for a host-only cookie; a reused, expired or malformed ticket is refused', async () => {
  const ticket = await launchTicket(anonymous, game.id);
  const first = await redeem(ticket);
  expect(first.status).toBe(204);
  const setCookie = first.response.headers['set-cookie']!.find((c) => c.startsWith(`${GAME_COOKIE}=`))!;
  expect(setCookie).toMatch(/; path=\//i);
  expect(setCookie).toMatch(/; httponly/i);
  expect(setCookie, 'works in a frame of another site, such as an app on localhost').toMatch(/; secure; samesite=none/i);
  expect(setCookie, 'host-only: no Domain attribute').not.toMatch(/; domain=/i);

  const again = await redeem(ticket);
  expect([again.status, JSON.parse(again.response.text).code]).toEqual([404, 'launch-expired']);

  const aged = await launchTicket(anonymous, game.id);
  psql(`update "GameLaunches" set "TicketExpiresAt" = now() - interval '1 second' where "Id" = ${literal(launchUuid(aged.launchId))}`);
  const expired = await redeem(aged);
  expect([expired.status, JSON.parse(expired.response.text).code]).toEqual([404, 'launch-expired']);

  const malformed = await redeem({ ...(await launchTicket(anonymous, game.id)), ticket: 'short' });
  expect([malformed.status, JSON.parse(malformed.response.text).code]).toEqual([400, 'invalid-request']);
});

test('a session ends when it expires, and its cookie is good only on its own launch host', async () => {
  const a = await openSession(anonymous, game.id);
  const b = await launchTicket(anonymous, game.id);
  expect((await gameFile(a.host, '/index.html', { cookie: a.cookie })).status).toBe(200);

  // Another launch's host refuses this launch's ticket (without spending it) and cookie; so does a launch id the
  // backend never issued.
  expect((await redeem(b, a.host)).status).toBe(404);
  expect((await gameFile(b.host, '/index.html', { cookie: a.cookie })).status).toBe(404);
  expect((await gameFile(gameHost(randomBytes(16).toString('hex')), '/index.html', { cookie: a.cookie })).status).toBe(404);
  expect((await redeem(b)).status).toBe(204);

  // Hosts that aren't a launch's (the app, the game domain itself, another label under it) never serve game files
  // or redeem tickets: nginx gives them the app, whose API refuses game hosts.
  for (const host of [new URL(APP).host, `${GAME_ROOT}:${HTTP_PORT}`, `g-x.${GAME_ROOT}:${HTTP_PORT}`]) {
    const file = await gameFile(host, '/index.html', { cookie: a.cookie });
    expect(file.text, host).not.toContain('Rocket Run');
    const session = await raw({ method: 'POST', url: `http://${host}/__session`, headers: { 'Content-Type': 'application/json' }, body: '{}' });
    expect(session.status, host).not.toBe(204);
    expect(session.headers['set-cookie'], host).toBeUndefined();
  }

  psql(`update "GameLaunches" set "SessionExpiresAt" = now() - interval '1 second' where "Id" = ${literal(launchUuid(a.launchId))}`);
  expect((await gameFile(a.host, '/index.html', { cookie: a.cookie })).status).toBe(404);
});

test('no app token or app cookie reaches the game origin, and the game cannot read the app', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'player');
  const requests: Request[] = [];
  page.on('request', (request) => requests.push(request));
  await play(page, game.id);
  const frame = gameFrameOf(page);
  const gameOrigin = new URL(frame.url()).origin;
  // The game's services panel asks the app for the leaderboard; the app calls the API with its own token.
  const panel = page.frameLocator(GAME_FRAME);
  await expect(panel.locator('#service-status')).toContainText('Ayrport connected.');
  await panel.locator('#leaderboard').click();
  await expect(panel.locator('#scores')).toContainText('"entries"');

  const toGame = requests.filter((r) => new URL(r.url()).origin === gameOrigin);
  expect(toGame.map((r) => new URL(r.url()).pathname)).toEqual(expect.arrayContaining(['/__launch', '/__session', '/index.html', '/game.mjs']));
  for (const request of toGame) {
    const headers = await request.allHeaders();
    expect(headers['authorization'], request.url()).toBeUndefined();
    const cookies = (headers['cookie'] ?? '').split(/;\s*/).filter(Boolean).map((c) => c.split('=')[0]);
    expect(cookies.filter((name) => name !== GAME_COOKIE), request.url()).toEqual([]);
  }
  const toApi = requests.filter((r) => r.url().startsWith(`${APP}/api/games/${game.id}/services`));
  expect(toApi.length, 'the app made the service calls').toBeGreaterThan(0);
  expect((await toApi[0]!.allHeaders())['authorization']).toMatch(/^Bearer /);

  const gameCookies = await context.cookies(gameOrigin);
  expect(gameCookies.map((c) => [c.name, c.domain, c.httpOnly])).toEqual([[GAME_COOKIE, new URL(gameOrigin).hostname, true]]);
  expect(await context.cookies(APP), 'the app keeps no cookies; its token is in its own storage').toEqual([]);

  const inside = await frame.evaluate(() => ({
    referrer: document.referrer,
    cookie: document.cookie,
    storage: Object.keys(localStorage),
    parent: (() => {
      try {
        return String(window.parent.localStorage.length);
      } catch (error) {
        return (error as Error).name;
      }
    })(),
    top: (() => {
      try {
        return window.top!.location.href;
      } catch (error) {
        return (error as Error).name;
      }
    })(),
  }));
  expect(inside).toEqual({ referrer: '', cookie: '', storage: [], parent: 'SecurityError', top: 'SecurityError' });
  expect(await page.evaluate(() => Object.keys(localStorage).some((k) => k.startsWith('oidc.user:')))).toBe(true);
  await expect(page.locator(GAME_FRAME)).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin allow-pointer-lock');
  await context.close();
});

test('the API, health endpoints and service workers do not exist on a game origin', async () => {
  const session = await openSession(anonymous, game.id);
  const token = `Bearer ${await userToken('player')}`;
  for (const path of ['/api/config', '/api/workspaces', `/api/games/${game.id}`, '/health', '/health/ready', '/health/live']) {
    const response = await gameFile(session.host, path, { cookie: session.cookie, headers: { Authorization: token } });
    expect(response.status, path).toBe(404);
  }
  const launch = await raw({ method: 'POST', url: `http://${session.host}/api/games/${game.id}/launch`, headers: { Authorization: token } });
  expect(launch.status).toBe(404);
  const worker = await gameFile(session.host, '/game.mjs', { cookie: session.cookie, headers: { 'Service-Worker': 'script' } });
  expect(worker.status).toBe(403);
  expect((await gameFile(session.host, '/game.mjs', { cookie: session.cookie })).status).toBe(200);
});

test('only the app may frame a game: its CSP names the app alone, and another site’s frame is blocked', async ({ browser }) => {
  const session = await openSession(anonymous, game.id);
  const ancestors = (csp: string | undefined) => /frame-ancestors ([^;]*)/.exec(csp ?? '')?.[1];
  const bootstrap = await gameFile(session.host, '/__launch');
  const index = await gameFile(session.host, '/index.html', { cookie: session.cookie });
  expect(bootstrap.headers['permissions-policy']).toContain('microphone=()');
  expect(index.headers['permissions-policy']).toContain('microphone=()');
  expect(ancestors(bootstrap.headers['content-security-policy'] as string)).toBe(APP);
  expect(ancestors(index.headers['content-security-policy'] as string)).toBe(APP);
  expect(index.headers['content-security-policy']).toContain("connect-src 'self' blob: data:; frame-src blob: data:;");
  const missing = await gameFile(session.host, '/not-in-the-release', { cookie: session.cookie });
  expect(missing.status).toBe(404);
  expect(missing.headers['content-security-policy']).toMatch(/^default-src 'none'; .*; sandbox$/);
  for (const answer of [bootstrap, index, missing]) expect(answer.headers['connection-allowlist']).toBe('(response-origin)');
  expect(index.headers['referrer-policy']).toBe('no-referrer');
  expect(index.headers['cache-control']).toBe('no-store');
  expect(index.headers['x-content-type-options']).toBe('nosniff');
  expect(index.headers['cross-origin-resource-policy']).toBe('same-origin');

  // A page on another site frames a fresh launch: Chromium refuses to render it, so its ticket is never spent.
  const ticket = await launchTicket(anonymous, game.id);
  const context = await browser.newContext();
  const page = await context.newPage();
  const attacker = `http://attacker.localhost:${HTTP_PORT}/`;
  await page.route(attacker, (route) =>
    route.fulfill({ contentType: 'text/html', body: `<!doctype html><iframe id="victim" src="${ticket.origin}/__launch#ticket=${ticket.ticket}"></iframe>` })
  );
  await page.goto(attacker);
  await expect.poll(() => page.frames().find((f) => f !== page.mainFrame())?.url()).toBe('chrome-error://chromewebdata/');
  await context.close();
  expect((await redeem(ticket)).status).toBe(204);
});

test('HEAD and Range requests get the same session, inventory and access checks', async () => {
  // A Team of its own, whose right to publish ends below.
  const crew = await team('isolation-crew', 'Isolation', 'publisher');
  const own = await publishPublic(publisher, await readyGame(publisher, crew.id, 'isolation-ranges'));
  const session = await openSession(anonymous, own.id);
  const full = await gameFile(session.host, '/game.mjs', { cookie: session.cookie });
  expect(full.status).toBe(200);
  const size = full.body.length;
  expect(full.headers['accept-ranges']).toBe('bytes');
  expect(full.headers['etag']).toMatch(/^"[0-9a-f]{64}"$/);

  const head = await gameFile(session.host, '/game.mjs', { cookie: session.cookie, method: 'HEAD' });
  expect([head.status, head.headers['content-length'], head.body.length]).toEqual([200, String(size), 0]);
  expect(head.headers['content-security-policy']).toContain('frame-ancestors');
  const part = await gameFile(session.host, '/game.mjs', { cookie: session.cookie, range: 'bytes=0-9' });
  expect([part.status, part.headers['content-range']]).toEqual([206, `bytes 0-9/${size}`]);
  expect(part.body.equals(full.body.subarray(0, 10))).toBe(true);
  const headPart = await gameFile(session.host, '/game.mjs', { cookie: session.cookie, method: 'HEAD', range: 'bytes=0-9' });
  expect([headPart.status, headPart.headers['content-length']]).toEqual([206, '10']);
  const outside = await gameFile(session.host, '/game.mjs', { cookie: session.cookie, range: `bytes=${size}-` });
  expect([outside.status, outside.headers['content-range']]).toEqual([416, `bytes */${size}`]);

  // Without the session, outside the release's inventory, and after access is lost: 404 for every method.
  for (const [what, request] of [
    ['no cookie, HEAD', gameFile(session.host, '/game.mjs', { method: 'HEAD' })],
    ['no cookie, Range', gameFile(session.host, '/game.mjs', { range: 'bytes=0-9' })],
    ['not in the release', gameFile(session.host, '/secret.txt', { cookie: session.cookie, method: 'HEAD' })],
    ['traversal', gameFile(session.host, '/../appsettings.json', { cookie: session.cookie, range: 'bytes=0-9' })],
  ] as const)
    expect((await request).status, what).toBe(404);
  const encoded = await gameFile(session.host, '/..%2F..%2Fappsettings.json', { cookie: session.cookie, method: 'HEAD' });
  expect([400, 404], 'an encoded traversal').toContain(encoded.status);
  await setPublishing(crew.id, false);
  expect((await gameFile(session.host, '/game.mjs', { cookie: session.cookie, method: 'HEAD' })).status).toBe(404);
  expect((await gameFile(session.host, '/game.mjs', { cookie: session.cookie, range: 'bytes=0-9' })).status).toBe(404);
  expect((await gameFile(session.host, '/game.mjs', { cookie: session.cookie })).status).toBe(404);
});
