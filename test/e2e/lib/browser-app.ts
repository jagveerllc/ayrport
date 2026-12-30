import { readFileSync } from 'node:fs';
import type { BrowserContext, Page } from '@playwright/test';

/** Nothing answers at these addresses. */
const signIn = { authority: 'https://login.example.test', clientId: 'ayrport' };
const accounts = 'https://accounts.example.test';

const example = JSON.parse(readFileSync(new URL('../../../examples/labels.json', import.meta.url), 'utf8')) as {
  Catalog: { Labels: Record<string, object[]> };
};
/** The labels of the example, as the API sends them. */
const labels = Object.fromEntries(Object.entries(example.Catalog.Labels).map(([kind, types]) =>
  [kind, types.map((type) => ({ boolean: false, values: [], ...type }))]));

/** `GET /api/config` of an instance where these kinds of titles can be found, opened and published. */
export function config({ kinds = ['game'], storyExcerpts = false, labeled = true, gameLibraries = [] as string[], authoring = true } = {}) {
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
        enabledKinds: kinds, readable: kinds, discoverable: kinds, publishable: kinds, labels: labeled ? labels : {},
      },
      storyExcerpts,
      gameLibraries,
    },
  };
}

/** Who made a title and how, as the API sends it. */
export const workBy = (author: string, more: object = {}) => ({
  author, language: 'en', minutes: 0, narrated: false, credits: '', license: '', process: '', accessibility: [], ...more,
});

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
