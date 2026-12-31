// Browser sessions: one context per person, signed in on Accounts' page. The signed-in state (the person in the app's
// localStorage and Accounts' cookie) is saved per project and person and reused by later contexts while its access token
// has a few minutes left. Otherwise, or when the app shows Sign in, they sign in again.
import { existsSync, mkdirSync, readFileSync } from 'node:fs';
import { expect, test, type Browser, type BrowserContext, type Page } from '@playwright/test';
import { person } from './accounts.ts';
import { ACCOUNTS, APP, STATE_DIR } from './env.ts';

export type Session = { context: BrowserContext; page: Page };

const USER_MENU = '[data-testid="user-menu"]';
const SIGN_IN = '[data-testid="sign-in"]';

/** Signs in from wherever the page is, starting with the app's Sign in button. */
export async function signInOnForm(page: Page, username: string): Promise<void> {
  await page.locator(SIGN_IN).first().click();
  await fillForm(page, username);
}

/** Fills in Accounts' page, once the app has sent the person there. */
export async function fillForm(page: Page, username: string): Promise<void> {
  await page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  await page.getByLabel('Username').fill(username);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
}

/** A new browser context without anyone signed in (an anonymous visitor). */
export async function visitor(browser: Browser, path = '/'): Promise<Session> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await page.goto(APP + path);
  await expect(page.locator('app-root')).toBeAttached();
  return { context, page };
}

/**
 * Whether a saved session still holds an access token for a few more minutes. An older one is signed in again on the
 * form rather than renewed: its refresh token may belong to a stack that has since been replaced, and the app would then
 * send requests without a token while it gives up renewing.
 */
function usable(statePath: string): boolean {
  if (!existsSync(statePath)) return false;
  try {
    const state = JSON.parse(readFileSync(statePath, 'utf8')) as { origins: { origin: string; localStorage: { name: string; value: string }[] }[] };
    const entry = state.origins.find((o) => o.origin === APP)?.localStorage.find((item) => item.name.startsWith('oidc.user:'));
    const expiresAt = entry ? (JSON.parse(entry.value) as { expires_at?: number }).expires_at : undefined;
    return !!expiresAt && expiresAt * 1000 > Date.now() + 120_000;
  } catch {
    return false;
  }
}

/**
 * A new browser context signed in as `username`, on `path` (the catalog by default). `fresh` signs in on the form
 * even when a usable saved session exists.
 */
export async function signIn(browser: Browser, username: string, options: { path?: string; fresh?: boolean } = {}): Promise<Session> {
  await person(username);
  mkdirSync(STATE_DIR, { recursive: true });
  const statePath = `${STATE_DIR}${test.info().project.name}-${username}.json`;
  const saved = !options.fresh && usable(statePath);
  const context = await browser.newContext(saved ? { storageState: statePath } : {});
  const page = await context.newPage();
  const path = options.path ?? '/';
  await page.goto(APP + path);
  // Signed in shows the user menu; signed out (or a saved session Accounts no longer honours), the Sign in button.
  const outcome = await Promise.race([
    page.locator(USER_MENU).waitFor({ timeout: 20_000 }).then(() => 'in' as const, () => 'stuck' as const),
    page.locator(SIGN_IN).first().waitFor({ timeout: 20_000 }).then(() => 'out' as const, () => 'stuck' as const),
  ]);
  if (outcome === 'stuck') {
    await context.close();
    throw new Error(`${username}: the app showed neither the user menu nor Sign in`);
  }
  if (outcome === 'out') {
    await signInOnForm(page, username);
    await page.waitForURL((url) => url.href.startsWith(APP) && !url.pathname.startsWith('/auth/'), { timeout: 30_000 });
    await expect(page.locator(USER_MENU)).toBeVisible({ timeout: 30_000 });
    if (new URL(page.url()).pathname + new URL(page.url()).search !== path) await page.goto(APP + path);
  }
  await context.storageState({ path: statePath });
  return { context, page };
}

/** Shows the page as in an installation with an AI model. `answer` is what the model proposes. */
export async function withAssistant(page: Page, answer?: (request: unknown) => object): Promise<void> {
  await page.route('**/api/config', async (route) => {
    const config = (await (await route.fetch()).json()) as { settings: object };
    const models = [{ id: 'stand-in', name: 'Stand-in', usageMultiplier: 1, default: true }];
    await route.fulfill({ json: { ...config, settings: { ...config.settings, ai: { models } } } });
  });
  await page.route('**/draft/assistant', (route) =>
    route.fulfill({
      json: route.request().method() === 'GET'
        ? { enabled: true, maximumFiles: 4, maximumCharacters: 16000 } : (answer?.(route.request().postDataJSON()) ?? {}),
    })
  );
  // The settings are read when the app starts.
  await page.reload();
}
