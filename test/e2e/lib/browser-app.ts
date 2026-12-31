import { readFileSync } from 'node:fs';
import type { BrowserContext, Page } from '@playwright/test';

/** Nothing answers at these addresses. */
const signIn = { authority: 'https://login.example.test', clientId: 'ayrport' };
const accounts = 'https://accounts.example.test';

const example = JSON.parse(readFileSync(new URL('../../../examples/labels.json', import.meta.url), 'utf8')) as {
  Catalog: { Labels: object[] };
};
/** The labels of the example, as the API sends them. */
const labels = example.Catalog.Labels.map((type) => ({ boolean: false, values: [], ...type }));

/** `GET /api/config` of an instance where titles can be found, opened and published. */
export function config({ labeled = true, workLibraries = [] as string[], authoring = true } = {}) {
  return {
    app: { name: 'Ayrport', version: '0.0.0' },
    signIn,
    account: {
      account: `${accounts}/?product=ayrport`,
      upgrade: `${accounts}/plans?product=ayrport`,
      decisions: `${accounts}/decisions?product=ayrport`,
    },
    customization: {
      version: 1,
      instance: { id: 'ayrport', productId: 'ayrport' },
      links: { support: 'mailto:help@example.test' },
      features: { authoring },
    },
    settings: {
      catalog: {
        readable: true, discoverable: true, publishable: true, labels: labeled ? labels : [],
      },
      workLibraries,
    },
  };
}

/** Opens the app as somebody who signed in earlier: the session the app keeps in the browser. */
export async function signedIn(target: Page | BrowserContext): Promise<void> {
  await target.addInitScript(({ authority, clientId }) => {
    if (window !== window.top) return;
    localStorage.setItem(`oidc.user:${authority}:${clientId}`, JSON.stringify({
      access_token: 'token', token_type: 'Bearer', profile: { sub: 'reader', name: 'Reader' },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    }));
  }, signIn);
}

/** Presses the browser's Back, and says what each frame after it showed. `look` runs in the page. */
export function goBack<T>(page: Page, look: () => T): Promise<T[]> {
  return page.evaluate((source) => new Promise<T[]>((resolve) => {
    const seen: T[] = [];
    const look = new Function(`return (${source})()`) as () => T;
    const frame = () => {
      seen.push(look());
      if (seen.length < 45) requestAnimationFrame(frame);
      else resolve(seen);
    };
    addEventListener('popstate', () => requestAnimationFrame(frame), { once: true });
    history.back();
  }), look.toString());
}

/** Playwright's pages are always in sight. This says that the person went to another tab, or came back. */
export const anotherTab = (page: Page, away: boolean) => page.evaluate((hidden) => {
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
  document.dispatchEvent(new Event('visibilitychange'));
}, away);
