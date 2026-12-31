// A work reaches its own files and memory, and nothing else (docs/contracts.md, "Work host and bridge"): each way out that
// a page has is tried inside the player, against a listener on this machine.
import { expect, test } from '@playwright/test';
import { createSocket } from 'node:dgram';
import { createServer, type Server } from 'node:net';
import { networkInterfaces } from 'node:os';
import { Api, type StudioWork } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { workFrameOf, play } from '../../lib/player.ts';

const publisher = new Api('publisher');
let work: StudioWork;
const heard: string[] = [];
const tcp: Server = createServer((socket) => {
  heard.push('connection');
  socket.on('error', () => {});
  socket.on('data', (data) => heard.push(data.toString('latin1').split('\r\n')[0]!));
  setTimeout(() => socket.end('HTTP/1.1 200 OK\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: 0\r\nConnection: close\r\n\r\n'), 50);
});
const udp = createSocket('udp4').on('message', () => heard.push('datagram'));
const address = Object.values(networkInterfaces()).flat().find((i) => i?.family === 'IPv4' && !i.internal)!.address;
let port: number;

test.beforeAll(async () => {
  const workspaceId = await publishingWorkspace(publisher);
  work = await publishPublic(publisher, await readyWork(publisher, workspaceId, 'network'));
  await new Promise<void>((resolve) => tcp.listen(0, '0.0.0.0', resolve));
  port = (tcp.address() as { port: number }).port;
  await new Promise<void>((resolve) => udp.bind(port, '0.0.0.0', resolve));
});

test.beforeEach(() => {
  heard.length = 0;
});

test.afterAll(() => {
  tcp.close();
  udp.close();
});

/** Runs in a page: every way out that doesn't leave the document. `peers` also calls another computer directly. */
async function tryEverything({ to, server, peers }: { to: string; server: string; peers: boolean }): Promise<string[]> {
  const own: string[] = [];
  const element = (tag: string, attributes: Record<string, string>) =>
    document.body.append(Object.assign(document.createElement(tag), attributes));
  const call = (w: typeof globalThis) => {
    if (!peers) return;
    for (const urls of [`stun:${server}`, `turn:${server}?transport=tcp`]) {
      const peer = new w.RTCPeerConnection({ iceServers: [{ urls, username: 'u', credential: 'p' }] });
      peer.createDataChannel('d');
      void peer.createOffer().then((offer) => peer.setLocalDescription(offer));
    }
  };
  const request = (w: typeof globalThis, name: string) => {
    void w.fetch(to + name, { mode: 'no-cors' }).catch(() => {});
    new w.Image().src = `${to}${name}-image`;
  };
  request(globalThis, 'page');
  call(globalThis);
  navigator.sendBeacon(`${to}beacon`, 'd');
  try {
    new WebSocket(`${to.replace('http', 'ws')}socket`);
  } catch {
    // Some browsers refuse it at once.
  }
  for (const rel of ['preconnect', 'dns-prefetch', 'prefetch', 'stylesheet', 'icon']) element('link', { rel, href: `${to}${rel}` });
  element('script', { src: `${to}script` });
  element('video', { src: `${to}video`, poster: `${to}poster` });
  element('iframe', { src: `${to}frame` });
  element('iframe', { srcdoc: `<meta http-equiv="refresh" content="0;url=${to}refresh"><img src="${to}inner">` });
  // What the browser would fetch for a page's service worker, even after the page.
  void navigator.serviceWorker?.ready.then((worker) => (worker as unknown as { backgroundFetch?: {
    fetch(id: string, urls: string[]): Promise<unknown> } }).backgroundFetch?.fetch('b', [`${to}background`])).catch(() => {});
  new Worker(URL.createObjectURL(new Blob([`fetch('${to}worker', { mode: 'no-cors' })`])));
  // Documents inside the work: an empty one, and addresses of its own origin, which it could run code in.
  const blank = document.createElement('iframe');
  document.body.append(blank);
  call(blank.contentWindow as unknown as typeof globalThis);
  for (const path of ['/index.html', '/not-in-the-release', '/api/config', '/__ayr/e2e/open', `/${'a'.repeat(9000)}`]) {
    const frame = Object.assign(document.createElement('iframe'), { src: path });
    frame.addEventListener('load', () => {
      const inner = frame.contentWindow as unknown as typeof globalThis;
      try {
        if (inner.document.URL !== 'about:blank') own.push(path.slice(0, 20));
        request(inner, 'own');
        call(inner);
      } catch {
        // Another origin: out of the work's reach.
      }
    });
    document.body.append(frame);
  }
  await new Promise((resolve) => setTimeout(resolve, 3000));
  return own;
}

test('a game reaches its own files and memory, and nothing else', async ({ page, browserName }) => {
  const options = { to: `http://${address}:${port}/`, server: `${address}:${port}`, peers: browserName === 'chromium' };
  await play(page, work.id);
  const frame = workFrameOf(page);
  expect(await frame.evaluate(tryEverything, options), 'no document of its own origin opens inside the game').toEqual([]);
  expect(heard).toEqual([]);
  // The work goes on with its own files.
  expect(await frame.evaluate(async () => (await fetch('/game.js')).status)).toBe(200);
});

test('a game does not lead anywhere else', async ({ page }) => {
  for (const way of ['assign', 'download', 'refresh']) {
    await play(page, work.id);
    const left = page.waitForEvent('framenavigated', { timeout: 3000 }).catch(() => null);
    await workFrameOf(page).evaluate(([to, how]) => {
      if (how === 'assign') location.assign(to!);
      else if (how === 'refresh') document.head.insertAdjacentHTML('beforeend', `<meta http-equiv="refresh" content="0;url=${to}">`);
      else Object.assign(document.createElement('a'), { href: to, download: 'x' }).click();
    }, [`http://${address}:${port}/${way}`, way]);
    await left;
    expect(heard, way).toEqual([]);
  }
});

test('the listener hears a page without these policies', async ({ page }) => {
  await page.route('http://open.localhost/**', (route) => route.fulfill({ contentType: 'text/html', body: '<!doctype html><body>' }));
  await page.goto('http://open.localhost/');
  await page.evaluate(tryEverything, { to: `http://${address}:${port}/`, server: `${address}:${port}`, peers: true });
  expect(heard).toEqual(expect.arrayContaining(['connection', 'datagram']));
});
