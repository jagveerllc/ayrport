import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config, signedIn } from '../../lib/browser-app.ts';

const source = {
  grantId: 'invite', sourceGameId: 'origin', releaseId: 'release-2',
  kind: 'game', title: 'Evening Rain', slug: 'evening-rain', credit: 'Harbor Press',
  termsVersion: 'pilot-1', terms: 'Publish for free with the required credit on this installation only.',
  components: ['Editable web project', 'Source files'], digest: 'b'.repeat(64),
};
const project = {
  kit: 'artifact-v1', recipe: 'static-v1',
  files: [{ path: 'index.html', text: '<p>Rain on the jetty.</p>' }],
};
const team = { id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true };
const base = '/api/workspaces/team/games/';
const item = {
  workspaceId: 'team', description: '', isHidden: false, suitability: 'general',
  stateToken: 'first', metadataRevision: 1, liveMetadataRevision: 1, contentNotes: '', tags: [],
};
const settings = (remixesEnabled: boolean) => {
  const site = config();
  return { ...site, settings: { ...site.settings, projectsEnabled: true, artifactStudioEnabled: true, remixesEnabled } };
};

async function checkPhone(page: Page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  const report = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
  expect(report.violations.filter(({ id, impact }) =>
    impact === 'serious' || impact === 'critical' || id === 'heading-order')).toEqual([]);
}

test.use({ viewport: { width: 360, height: 800 }, reducedMotion: 'reduce' });

test('a phone editor reviews the release, consents per workspace and retries the same private copy', async ({ page, context }) => {
  await signedIn(context);
  const copy = base + 'copy';
  const responses: Record<string, unknown> = {
    '/api/config': settings(true),
    '/api/workspaces': [
      team, { ...team, id: 'member', name: 'Field', slug: 'field', role: 'Member' },
      { ...team, id: 'viewer', slug: 'readonly', role: 'Viewer', canPublish: false },
      { ...team, id: 'lapsed', slug: 'lapsed', canPublish: false },
    ],
    '/api/explore': { items: [], nextCursor: null },
    '/api/remixes': [source],
    '/api/remixes/invite': source,
    [copy]: {
      ...item, kind: 'game', id: 'copy', title: 'Night', slug: 'night', remixCredit: source.credit,
      audience: 'Private', isPublished: false, hasValidatedRelease: false, activeReleaseId: null,
    },
    [copy + '/retention']: { releases: [] },
    [copy + '/media']: { items: [] },
    [copy + '/achievements']: { achievements: [] },
  };
  const attempts: unknown[] = [];
  await context.route('**/api/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (path === '/api/workspaces/team/remixes' && request.method() === 'POST') {
      attempts.push(request.postDataJSON());
      return attempts.length === 1
        ? route.fulfill({ status: 503, json: { title: 'Please try again.' } })
        : route.fulfill({ status: 201, json: responses[copy] });
    }
    if (path === copy + '/draft') {
      expect(request.method()).toBe('GET');
      return route.fulfill({ json: {
        content: project, releaseId: null, revision: 'draft-1',
      }, headers: { 'X-Ayrport-Release-Revision': '0' } });
    }
    expect(request.method()).toBe('GET');
    return route.fulfill({ json: responses[path] ?? [] });
  });
  await page.goto('/explore');
  await page.getByRole('link', { name: 'Make your own' }).click();
  await expect(page.getByRole('link', { name: 'Start an original project in Studio' })).toBeVisible();
  const offer = page.getByRole('button', { name: /Evening Rain/ });
  await expect(offer).toBeVisible();
  await checkPhone(page);
  await offer.click();
  const review = page.getByRole('dialog');
  await expect(review).toContainText('Editable web project');
  await expect(review).toContainText(source.releaseId);
  await expect(review).toContainText(source.credit);
  await expect(review).toContainText(source.terms);
  await expect(review.getByRole('link', { name: /Preview published/ })).toHaveAttribute('href', '/artifacts/origin');
  const create = review.getByRole('button', { name: 'Create private draft' });
  await expect(create).toBeDisabled();
  const destination = review.getByRole('combobox');
  await expect(destination.getByRole('option')).toHaveCount(3);
  await destination.selectOption('member');
  const accept = review.getByRole('checkbox');
  await accept.check();
  await destination.selectOption('team');
  await expect(accept).not.toBeChecked();
  await expect(create).toBeDisabled();
  await review.getByRole('textbox', { name: 'Draft title' }).fill('Night');
  await accept.check();
  await checkPhone(page);
  expect(attempts).toHaveLength(0);
  await create.click();
  await expect(review.getByRole('alert').filter({ hasText: /unavailable/ })).toBeVisible();
  await create.click();
  await expect(page).toHaveURL('/w/arcade/games/copy/edit');
  await page.getByRole('button', { name: 'Files & code' }).click();
  const text = page.getByRole('textbox', { name: 'Edit index.html' });
  await expect(text).toHaveValue('<p>Rain on the jetty.</p>');
  expect(attempts).toHaveLength(2);
  expect(attempts[1]).toEqual(attempts[0]);
  expect(attempts[0]).toEqual({
    grantId: 'invite', requestId: expect.stringMatching(/^[a-f0-9-]{36}$/), digest: source.digest,
    termsVersion: 'pilot-1', title: 'Night', accepted: true,
  });
  responses['/api/config'] = settings(false);
  await page.reload();
  await page.getByRole('button', { name: 'Files & code' }).click();
  await expect(text).toHaveValue('<p>Rain on the jetty.</p>');
  await page.getByRole('link', { name: 'Manage', exact: true }).first().click();
  await expect(page.getByText(/Permanent remix credit/)).toContainText(source.credit);
  await page.getByRole('tab', { name: 'Details' }).click();
  await expect(page.getByText('Support link', { exact: true })).toHaveCount(0);
  await expect(page.getByText('License', { exact: true })).toHaveCount(0);
  await expect(page.getByText('Community remixes')).toHaveCount(0);
  await page.goto('/explore');
  await expect(page.getByText('Nothing to explore yet')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Make your own' })).toHaveCount(0);
});

test('an owner reviews a web artifact and can still withdraw while new remixes are paused', async ({ page, context }) => {
  await signedIn(context);
  const game = base + 'origin';
  const responses: Record<string, unknown> = {
    '/api/config': settings(true),
    '/api/workspaces': [team],
    [game]: {
      ...item, id: 'origin', kind: 'game', title: source.title, slug: source.slug,
      audience: 'Public', isPublished: true, hasValidatedRelease: true, activeReleaseId: 'release-2',
    },
    [game + '/releases']: [{ id: 'release-2', createdAt: '2026-09-02T12:00:00Z', version: '2' }],
    [game + '/retention']: { releases: [] },
    [game + '/media']: { items: [] },
    [game + '/achievements']: { achievements: [] },
  };
  let grant: string | null = null;
  let paused = false;
  await context.route('**/api/**', route => {
    const request = route.request();
    const { pathname, searchParams } = new URL(request.url());
    if (pathname === game + '/remix') {
      if (request.method() === 'POST') {
        expect(request.postDataJSON()).toEqual({
          releaseId: 'release-2', digest: source.digest, termsVersion: source.termsVersion, terms: source.terms,
          rightsConfirmed: true, credit: 'Skyline',
        });
        grant = 'grant-1';
      }
      if (request.method() === 'DELETE') {
        expect(searchParams.get('grantId')).toBe(grant);
        grant = null;
        return route.fulfill({ status: 204 });
      }
      return route.fulfill({ json: {
        offer: paused ? null : { ...source, grantId: grant, credit: grant ? 'Skyline' : source.credit },
        activeGrantId: grant, sourcePreview: paused ? null : JSON.stringify(project),
      } });
    }
    expect(request.method()).toBe('GET');
    return route.fulfill({ json: responses[pathname] ?? [] });
  });
  await page.goto('/w/arcade/games/origin#remix');
  await page.getByRole('button', { name: 'Review remix offer' }).click();
  await page.getByText('Review editable source').click();
  await expect(page.getByText(/artifact-v1/)).toBeVisible();
  const invite = page.getByRole('button', { name: 'Offer this release in Explore' });
  await expect(invite).toBeDisabled();
  const consent = page.getByRole('checkbox', { name: /right to share/ });
  await consent.check();
  await page.getByRole('textbox', { name: 'Required public credit' }).fill('Skyline');
  await expect(consent).not.toBeChecked();
  await consent.check();
  await invite.click();
  await expect(page.getByText(/Permanent credit/)).toContainText('Skyline');
  expect(grant).toBe('grant-1');
  responses['/api/config'] = settings(false);
  responses[game] = { ...(responses[game] as object), hasRemixGrant: true };
  paused = true;
  await page.reload();
  await page.getByRole('button', { name: 'Manage offer' }).click();
  await expect(invite).toHaveCount(0);
  await page.getByRole('button', { name: 'Withdraw offer' }).click();
  const confirm = page.getByRole('alertdialog');
  await expect(confirm).toContainText('Existing authorized copies');
  await confirm.getByRole('button', { name: 'Withdraw offer' }).click();
  await expect(page.getByText(/Offer withdrawn/)).toBeVisible();
  expect(grant).toBeNull();
});
