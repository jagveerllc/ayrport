// A work of an .ayr file as its own address serves it, for the tests without a server: the page that lets the frame in, and
// a page that talks to the app through the format's SDK.
import { readFileSync } from 'node:fs';
import type { BrowserContext, Page } from '@playwright/test';

const sdk = readFileSync(
  new URL('../../../spa/ayrport/node_modules/@jagveerllc/ayrport-sdk/dist/ayrport.js', import.meta.url), 'utf8');

/**
 * `script` runs as a module after the SDK has met the player, with `player` and `preview`, and `body` stands before it.
 * Both are the work's page at every address of `origins`.
 */
export const workPage = (script: string, body = '') => `<!doctype html><html lang="en"><meta charset="utf-8"><title>Work</title>
  <style>body { margin: 0; min-height: 100vh; background: midnightblue; color: white }</style><body>${body}
  <script type="module">
    import { connect } from '/ayrport.js';
    const preview = new URLSearchParams(location.search).get('preview');
    const player = await connect({ preview });
    ${script}
  </script>`;

/** Serves the page at every address that `origins` matches. */
export async function serveWorks(target: Page | BrowserContext, origins: string, html: string): Promise<void> {
  await target.route(origins + '/**', (route) => {
    const { pathname } = new URL(route.request().url());
    if (pathname === '/ayrport.js') return route.fulfill({ contentType: 'text/javascript', body: sdk });
    if (pathname === '/index.html') return route.fulfill({ contentType: 'text/html', body: html });
    const own = /^\/__ayr\/(clean|open)$/.exec(pathname)?.[1];
    if (own) return route.fulfill({
      contentType: 'text/html',
      body: `<script>addEventListener('load', () => parent.postMessage({ ayrport: '${own}' }, '*'))</script>`,
    });
    return route.fulfill({ status: 404 });
  });
}

interface Contents {
  title?: string;
  uses?: string[];
  display?: { layout?: string; sound?: string };
}

/** The server's answer to a start of the work on `origin`. */
export function launchOf(origin: string, { canSave = false, contents = {} as Contents, preview = null as null | {
  id: string; mode: string; title: string; seconds: number } } = {}) {
  return {
    launchId: 'launch-' + (preview?.id ?? 'work'), releaseId: 'release-1', clean: origin + '/__ayr/clean', address: origin + '/__ayr/open#ticket=once', origin,
    expiresAt: '2040-01-01T00:00:00Z', entry: 'index.html' + (preview ? '?preview=' + preview.id : ''), chapter: null,
    bytes: 1000, canSave, preview,
    contents: {
      id: 'org.example.orbit', version: '1.0.0', fingerprint: '0'.repeat(64), title: 'Orbit', language: 'en', action: 'play',
      uses: ['saves'], ...contents,
    },
  };
}
