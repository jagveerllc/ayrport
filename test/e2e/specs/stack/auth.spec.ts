// Signing in on Accounts' page and out again.
import { expect, test } from '@playwright/test';
import { emailOf, endSessions, personalWorkspace, subjectOf } from '../../lib/accounts.ts';
import { Api } from '../../lib/api.ts';
import { ACCOUNTS, APP } from '../../lib/env.ts';
import { signIn, signInOnForm, visitor } from '../../lib/session.ts';

/** The person the web app keeps in localStorage (oidc-client-ts), or null. */
const signedInAs = (page: import('@playwright/test').Page) =>
  page.evaluate(() => {
    const key = Object.keys(localStorage).find((k) => k.startsWith('oidc.user:'));
    return key ? (JSON.parse(localStorage.getItem(key)!) as { profile: { sub: string } }).profile.sub : null;
  });

test('a visitor signs in and out again, and the session ends in Accounts too', async ({ browser }) => {
  const { context, page } = await visitor(browser);
  await expect(page.getByTestId('user-menu')).toHaveCount(0);
  await signInOnForm(page, 'publisher');
  await page.waitForURL((url) => url.href.startsWith(APP) && !url.pathname.startsWith('/auth/'));
  await expect(page.getByTestId('user-menu')).toBeVisible();
  expect(await signedInAs(page)).toBe(await subjectOf('publisher'));

  await page.getByTestId('user-menu').click();
  await expect(page.getByRole('menu')).toContainText(emailOf({ username: 'publisher' }));
  // Accounts ends its session and sends the person back to a page loaded anew. The address alone doesn't say so: it is ours before, too.
  await page.waitForLoadState();
  const back = page.waitForEvent('load');
  await page.getByTestId('sign-out').click();
  await back;
  await page.waitForURL((url) => url.href.startsWith(APP) && !url.pathname.startsWith('/auth/'), { timeout: 30_000 });
  await expect(page.getByTestId('sign-in').first()).toBeVisible();
  expect(await signedInAs(page)).toBeNull();

  // A protected page asks to sign in, and Accounts asks who it is again.
  await page.goto(`${APP}/studio`);
  await expect(page).toHaveURL(/\/signin\?returnUrl=%2Fstudio$/);
  await page.getByTestId('sign-in').click();
  await page.waitForURL((url) => url.href.startsWith(ACCOUNTS));
  await expect(page.getByLabel('Username')).toBeVisible();
  await context.close();
});

test('a protected page sends a signed-out visitor to sign in, then back to it', async ({ browser }) => {
  const { slug } = await personalWorkspace(new Api('publisher'));
  const { context, page } = await visitor(browser, '/studio');
  await expect(page).toHaveURL(/\/signin\?returnUrl=%2Fstudio$/);
  await signInOnForm(page, 'publisher');
  // /studio opens the person's workspace.
  await expect(page).toHaveURL(new RegExp(`/w/${slug}$`), { timeout: 30_000 });
  await expect(page.getByRole('heading', { name: 'Creator studio' })).toBeVisible();
  await context.close();
});

test('a session that Accounts ended sends the person to sign in, then back to where they were', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'returning', { fresh: true });
  // End the session in Accounts and let the stored access token run out, so the app has to renew it.
  await endSessions('returning');
  await page.evaluate(() => {
    for (const key of Object.keys(localStorage).filter((k) => k.startsWith('oidc.user:'))) {
      const user = JSON.parse(localStorage.getItem(key)!) as { expires_at: number };
      user.expires_at = Math.floor(Date.now() / 1000) - 60;
      localStorage.setItem(key, JSON.stringify(user));
    }
  });
  const { slug } = await personalWorkspace(new Api('returning'));
  await page.goto(`${APP}/w/${slug}`);
  await expect(page.getByTestId('sign-in').first()).toBeVisible({ timeout: 20_000 });
  await expect(page).toHaveURL(new RegExp(`/signin\\?returnUrl=%2Fw%2F${slug}$`));
  await signInOnForm(page, 'returning');
  await expect(page).toHaveURL(new RegExp(`/w/${slug}$`), { timeout: 30_000 });
  await context.close();
});

test('the API answers 401 without a valid token', async () => {
  const anonymous = new Api();
  expect((await anonymous.call('GET', '/workspaces')).status).toBe(401);
  expect((await anonymous.call('GET', '/workspaces', undefined, { Authorization: 'Bearer not-a-token' })).status).toBe(401);
});
