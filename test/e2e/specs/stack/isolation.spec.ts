// Work-origin isolation (docs/contracts.md, "Work host and bridge"; CLAUDE.md, "Work isolation invariants"): every
// launch on an origin of its own, one-use tickets, host-bound sessions, no app credentials on the work origin, no API
// there, the app as the only frame ancestor, and the same checks for HEAD and Range requests.
import { expect, test, type Request } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { setPublishing, team, userToken } from '../../lib/accounts.ts';
import { Api, type StudioWork } from '../../lib/api.ts';
import { WORK_COOKIE, workFile, workHost, launchTicket, openSession, redeem } from '../../lib/delivery.ts';
import { APP, WORK_ROOT, HTTP_PORT } from '../../lib/env.ts';
import { raw } from '../../lib/http.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { WORK_FRAME, workFrameOf, play } from '../../lib/player.ts';
import { signIn } from '../../lib/session.ts';
import { literal, psql } from '../../lib/stack.ts';

const publisher = new Api('publisher');
const anonymous = new Api();
let work: StudioWork;

/** The launch row's id (a UUID) for a g-l label's 32 hex digits. */
const launchUuid = (hex: string) => `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  work = await publishPublic(publisher, await readyWork(publisher, workspaceId, 'isolation'));
});

test('every launch gets an origin of its own, and the ticket travels only in the fragment', async () => {
  const first = await anonymous.launch(work.id);
  const second = await anonymous.launch(work.id);
  expect(first.status).toBe(200);
  expect(first.headers.get('cache-control')).toBe('no-store');
  const origin = new RegExp(`^http://g-l[0-9a-f]{32}\\.${WORK_ROOT.replace(/\./g, '\\.')}:${HTTP_PORT}$`);
  expect(first.json.origin).toMatch(origin);
  expect(second.json.origin).toMatch(origin);
  expect(second.json.origin).not.toBe(first.json.origin);
  const url = new URL(first.json.address);
  expect(url.origin).toBe(first.json.origin);
  expect(url.pathname, 'in a folder that no other start has').toMatch(/^\/__ayr\/[\w-]{43}\/open$/);
  expect(url.search).toBe('');
  expect(url.hash).toMatch(/^#[A-Za-z0-9_-]{43}$/);
  expect(first.json.canSave).toBe(false);
});

test('a ticket redeems once for a host-only cookie; a reused, expired or malformed ticket is refused', async () => {
  const ticket = await launchTicket(anonymous, work.id);
  const first = await redeem(ticket);
  expect(first.status).toBe(200);
  const setCookie = first.response.headers['set-cookie']!.find((c) => c.startsWith(`${WORK_COOKIE}=`))!;
  expect(setCookie).toMatch(/; path=\//i);
  expect(setCookie).toMatch(/; httponly/i);
  expect(setCookie, 'works in a frame of another site, such as an app on localhost').toMatch(/; secure; samesite=none/i);
  expect(setCookie, 'host-only: no Domain attribute').not.toMatch(/; domain=/i);

  const again = await redeem(ticket);
  expect([again.status, JSON.parse(again.response.text).code]).toEqual([404, 'launch-expired']);

  const aged = await launchTicket(anonymous, work.id);
  psql(`update "WorkLaunches" set "TicketExpiresAt" = now() - interval '1 second' where "Id" = ${literal(launchUuid(aged.launchId))}`);
  const expired = await redeem(aged);
  expect([expired.status, JSON.parse(expired.response.text).code]).toEqual([404, 'launch-expired']);

  const malformed = await redeem({ ...(await launchTicket(anonymous, work.id)), ticket: 'short' });
  expect([malformed.status, JSON.parse(malformed.response.text).code]).toEqual([400, 'invalid-request']);
});

test('a session ends when it expires, and its cookie is good only on its own launch host', async () => {
  const a = await openSession(anonymous, work.id);
  const b = await launchTicket(anonymous, work.id);
  expect((await workFile(a.host, '/index.html', { cookie: a.cookie })).status).toBe(200);

  // Another launch's host refuses this launch's ticket (without spending it) and cookie; so does a launch id the
  // backend never issued.
  expect((await redeem(b, a.host)).status).toBe(404);
  expect((await workFile(b.host, '/index.html', { cookie: a.cookie })).status).toBe(404);
  expect((await workFile(workHost(randomBytes(16).toString('hex')), '/index.html', { cookie: a.cookie })).status).toBe(404);
  expect((await redeem(b)).status).toBe(200);

  // Hosts that aren't a launch's (the app, the work domain itself, another label under it) never serve work files
  // or redeem tickets: nginx gives them the app, whose API refuses work hosts.
  for (const host of [new URL(APP).host, `${WORK_ROOT}:${HTTP_PORT}`, `g-x.${WORK_ROOT}:${HTTP_PORT}`]) {
    const file = await workFile(host, '/index.html', { cookie: a.cookie });
    expect(file.text, host).not.toContain('Rocket Run');
    const session = await raw({ method: 'POST', url: `http://${host}/__ayr/e2e/session`, headers: { 'Content-Type': 'application/json' }, body: '{}' });
    expect(session.status, host).not.toBe(200);
    expect(session.headers['set-cookie'], host).toBeUndefined();
  }

  psql(`update "WorkLaunches" set "SessionExpiresAt" = now() - interval '1 second' where "Id" = ${literal(launchUuid(a.launchId))}`);
  expect((await workFile(a.host, '/index.html', { cookie: a.cookie })).status).toBe(404);
});

test('no app token or app cookie reaches the game origin, and the game cannot read the app', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'player');
  const requests: Request[] = [];
  // The service worker's own requests too.
  context.on('request', (request) => requests.push(request));
  await play(page, work.id);
  const frame = workFrameOf(page);
  const workOrigin = new URL(frame.url()).origin;
  // The work's services panel asks the app for the score list; the app calls the API with its own token.
  const panel = page.frameLocator(WORK_FRAME);
  await panel.locator('#leaderboard').click();
  await expect(panel.locator('#scores')).toHaveText('[]');

  const toWork = requests.filter((r) => new URL(r.url()).origin === workOrigin);
  const paths = (list: Request[]) => list.map((r) => new URL(r.url()).pathname.replace(/^\/__ayr\/.*\//, '/__ayr/'));
  expect(paths(toWork)).toEqual(expect.arrayContaining(['/__ayr/open', '/__ayr/session', '/index.html', '/game.js']));
  for (const request of toWork) {
    const headers = await request.allHeaders();
    expect(headers['authorization'], request.url()).toBeUndefined();
    expect(headers['cookie'], request.url()).toBeUndefined();
  }
  expect(paths(toWork.filter((r) => r.serviceWorker()))).toEqual(expect.arrayContaining(['/index.html', '/game.js']));
  const toApi = requests.filter((r) => r.url().startsWith(`${APP}/api/works/${work.id}/services`));
  expect(toApi.length, 'the app made the service calls').toBeGreaterThan(0);
  expect((await toApi[0]!.allHeaders())['authorization']).toMatch(/^Bearer /);

  const workCookies = await context.cookies(workOrigin);
  expect(workCookies.map((c) => [c.name, c.domain, c.httpOnly])).toEqual([[WORK_COOKIE, new URL(workOrigin).hostname, true]]);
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
  // Of the app it knows the address, which every message to it has too, and never the page.
  expect(inside).toEqual({ referrer: `${APP}/`, cookie: '', storage: [], parent: 'SecurityError', top: 'SecurityError' });
  expect(await page.evaluate(() => Object.keys(localStorage).some((k) => k.startsWith('oidc.user:')))).toBe(true);
  await expect(page.locator(WORK_FRAME)).toHaveAttribute('sandbox', 'allow-scripts allow-same-origin allow-forms allow-pointer-lock');
  await context.close();
});

test('what a work leaves on the domain of all works reaches no other start, and nothing of a start stays', async ({ browser }) => {
  const context = await browser.newContext();
  const page = await context.newPage();
  await play(page, work.id);
  const first = new URL(workFrameOf(page).url()).origin;
  const left = await workFrameOf(page).evaluate((domain) => {
    for (const path of ['/', '/__ayr', '/__ayr/', '/index.html', '/game.js'])
      for (const kind of ['', '; Partitioned'])
        document.cookie = `left${path.length}${kind.length}=1; Path=${path}; Domain=${domain}; Max-Age=3600; Secure; SameSite=None${kind}`;
    localStorage.setItem('left', '1');
    return document.cookie;
  }, WORK_ROOT);
  expect(left).toContain('left10=1');

  const over = page.waitForResponse((response) => response.url().startsWith(first) && response.url().endsWith('/close'));
  await page.getByRole('link', { name: 'All artifacts' }).click();
  await over;
  await page.evaluate((src) => document.body.append(Object.assign(document.createElement('iframe'), { src })), `${first}/__ayr/e2e/open`);
  const stays = () => page.frames().find((frame) => frame.url() === `${first}/__ayr/e2e/open`)?.evaluate(() => localStorage.length);
  await expect.poll(stays, { message: 'the browser forgets a start that is over' }).toBe(0);
  const requests: Request[] = [];
  context.on('request', (request) => requests.push(request));
  await play(page, work.id);
  const origin = new URL(workFrameOf(page).url()).origin;
  const toWork = requests.filter((r) => r.url().startsWith(origin) && (r.serviceWorker() || r.url().includes('/__ayr/')));
  expect(toWork.length).toBeGreaterThan(4);
  for (const request of toWork) expect((await request.allHeaders())['cookie'], request.url()).toBeUndefined();
  expect(await workFrameOf(page).evaluate(() => document.cookie)).toBe('');
  await context.close();
});

test('a browser without service workers starts a work with the cookie', async ({ browser }) => {
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();
  await play(page, work.id);
  const frame = workFrameOf(page);
  expect(await frame.evaluate(async () => (await fetch('/game.js')).status)).toBe(200);
  const workCookies = await context.cookies(new URL(frame.url()).origin);
  expect(workCookies.map((c) => [c.name, c.domain, c.httpOnly])).toContainEqual([WORK_COOKIE, new URL(frame.url()).hostname, true]);
  await context.close();
});

test('the API, health endpoints and service workers do not exist on a game origin', async () => {
  const session = await openSession(anonymous, work.id);
  const token = `Bearer ${await userToken('player')}`;
  for (const path of ['/api/config', '/api/workspaces', `/api/works/${work.id}`, '/health', '/health/ready', '/health/live']) {
    const response = await workFile(session.host, path, { cookie: session.cookie, headers: { Authorization: token } });
    expect(response.status, path).toBe(404);
  }
  const launch = await raw({ method: 'POST', url: `http://${session.host}/api/works/${work.id}/launch`, headers: { Authorization: token } });
  expect(launch.status).toBe(404);
  const asWorker = (path: string) => workFile(session.host, path, { cookie: session.cookie, headers: { 'Service-Worker': 'script' } });
  expect((await asWorker('/game.js')).status).toBe(404);
  expect((await asWorker('/__ayr/e2e/worker.js')).status, 'Ayrport’s own').toBe(200);
  expect((await workFile(session.host, '/game.js', { cookie: session.cookie })).status).toBe(200);
});

test('only the app may frame a game: its CSP names no other site, and another site’s frame is blocked', async ({ browser }) => {
  const session = await openSession(anonymous, work.id);
  const ancestors = (csp: string | undefined) => /frame-ancestors ([^;]*)/.exec(csp ?? '')?.[1];
  const bootstrap = await workFile(session.host, '/__ayr/e2e/open');
  const index = await workFile(session.host, '/index.html', { cookie: session.cookie });
  expect(bootstrap.headers['permissions-policy']).toContain('microphone=()');
  expect(index.headers['permissions-policy']).toContain('microphone=()');
  expect(ancestors(bootstrap.headers['content-security-policy'] as string)).toBe(APP);
  expect(ancestors(index.headers['content-security-policy'] as string), 'the app, and the work itself').toBe(`'self' ${APP}`);
  expect(index.headers['content-security-policy']).toContain("connect-src 'self' blob: data:;");
  const missing = await workFile(session.host, '/not-in-the-release', { cookie: session.cookie });
  expect(missing.status).toBe(404);
  expect(missing.headers['content-security-policy']).toBe("default-src 'none'; sandbox");
  for (const answer of [bootstrap, index, missing]) expect(answer.headers['connection-allowlist']).toBe('(response-origin)');
  expect(index.headers['referrer-policy']).toBe('no-referrer');
  expect(index.headers['cache-control']).toBe('no-store');
  expect(index.headers['x-content-type-options']).toBe('nosniff');
  expect(index.headers['cross-origin-resource-policy']).toBe('same-origin');

  // A page on another site frames a fresh launch: Chromium refuses to render it, so its ticket is never spent.
  const ticket = await launchTicket(anonymous, work.id);
  const context = await browser.newContext();
  const page = await context.newPage();
  const attacker = `http://attacker.localhost:${HTTP_PORT}/`;
  await page.route(attacker, (route) =>
    route.fulfill({ contentType: 'text/html', body: `<!doctype html><iframe id="victim" src="${ticket.origin}/__ayr/e2e/open#${ticket.ticket}"></iframe>` })
  );
  await page.goto(attacker);
  await expect.poll(() => page.frames().find((f) => f !== page.mainFrame())?.url()).toBe('chrome-error://chromewebdata/');
  await context.close();
  expect((await redeem(ticket)).status).toBe(200);
});

test('HEAD and Range requests get the same session, inventory and access checks', async () => {
  // A Team of its own, whose right to publish ends below.
  const crew = await team('isolation-crew', 'Isolation', 'publisher');
  const own = await publishPublic(publisher, await readyWork(publisher, crew.id, 'isolation-ranges'));
  const session = await openSession(anonymous, own.id);
  const full = await workFile(session.host, '/game.js', { cookie: session.cookie });
  expect(full.status).toBe(200);
  const size = full.body.length;
  expect(full.headers['accept-ranges']).toBe('bytes');
  expect(full.headers['etag']).toMatch(/^"[0-9a-f]{64}"$/);

  const head = await workFile(session.host, '/game.js', { cookie: session.cookie, method: 'HEAD' });
  expect([head.status, head.headers['content-length'], head.body.length]).toEqual([200, String(size), 0]);
  expect(head.headers['content-security-policy']).toContain('frame-ancestors');
  const part = await workFile(session.host, '/game.js', { cookie: session.cookie, range: 'bytes=0-9' });
  expect([part.status, part.headers['content-range']]).toEqual([206, `bytes 0-9/${size}`]);
  expect(part.body.equals(full.body.subarray(0, 10))).toBe(true);
  const headPart = await workFile(session.host, '/game.js', { cookie: session.cookie, method: 'HEAD', range: 'bytes=0-9' });
  expect([headPart.status, headPart.headers['content-length']]).toEqual([206, '10']);
  const outside = await workFile(session.host, '/game.js', { cookie: session.cookie, range: `bytes=${size}-` });
  expect([outside.status, outside.headers['content-range']]).toEqual([416, `bytes */${size}`]);

  // Without the session, outside the release's inventory, and after access is lost: 404 for every method.
  for (const [what, request] of [
    ['no cookie, HEAD', workFile(session.host, '/game.js', { method: 'HEAD' })],
    ['no cookie, Range', workFile(session.host, '/game.js', { range: 'bytes=0-9' })],
    ['not in the release', workFile(session.host, '/secret.txt', { cookie: session.cookie, method: 'HEAD' })],
    ['traversal', workFile(session.host, '/../appsettings.json', { cookie: session.cookie, range: 'bytes=0-9' })],
  ] as const)
    expect((await request).status, what).toBe(404);
  const encoded = await workFile(session.host, '/..%2F..%2Fappsettings.json', { cookie: session.cookie, method: 'HEAD' });
  expect([400, 404], 'an encoded traversal').toContain(encoded.status);
  await setPublishing(crew.id, false);
  expect((await workFile(session.host, '/game.js', { cookie: session.cookie, method: 'HEAD' })).status).toBe(404);
  expect((await workFile(session.host, '/game.js', { cookie: session.cookie, range: 'bytes=0-9' })).status).toBe(404);
  expect((await workFile(session.host, '/game.js', { cookie: session.cookie })).status).toBe(404);
});
