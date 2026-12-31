// The retention policy (docs/configuration.md#retention). compose.e2e.yaml sets every period to 30 days,
// so nothing is due during a run: the studio tells a work's editors when its builds or an inactive release will be
// removed, and every version downloads as the file it came from, for its editors only, also after the publishing right
// ended.
import { readFileSync } from 'node:fs';
import { expect, test } from '@playwright/test';
import { setPublishing, team as createTeam, type AccountsWorkspace } from '../../lib/accounts.ts';
import { Api, type Retention, type StudioWork } from '../../lib/api.ts';
import { RUN } from '../../lib/env.ts';
import { nextVersion, readyWork, sampleFile, titleOf } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const player = new Api('player');
const anonymous = new Api();
const DAY = 24 * 60 * 60 * 1000;
let team: AccountsWorkspace;
let work: StudioWork;
let firstRelease = '';
let sent: Buffer;

const downloads = (releaseId: string) => `/workspaces/${team.id}/works/${work.id}/releases/${releaseId}/downloads`;
const retention = () => publisher.get<Retention>(`/workspaces/${team.id}/works/${work.id}/retention`);

test.beforeAll(async () => {
  // A team of its own: ending its plan affects no other spec.
  team = await createTeam('retention', 'Retention', 'publisher');
  sent = await sampleFile({ title: titleOf('retention') });
  work = await readyWork(publisher, team.id, 'retention', sent);
  firstRelease = work.activeReleaseId!;
});

test('a version downloads as exactly the file that was uploaded, for its editors and nobody else', async ({ browser }) => {
  const { address, name, bytes } = await publisher.post<{ address: string; name: string; bytes: number }>(downloads(firstRelease));
  expect([name, bytes]).toEqual([`${work.slug}-1.0.0.ayr`, sent.length]);
  // The address is enough: a link needs no sign-in, and works for a few minutes.
  const download = await new Api().download(address.replace(/^\/api/, ''));
  expect(download.status).toBe(200);
  expect(download.headers.get('content-type')).toBe('application/vnd.ayrport.ayr+zip');
  expect(download.headers.get('content-disposition')).toContain(`attachment; filename="${name}"`);
  expect(download.headers.get('x-content-type-options')).toBe('nosniff');
  expect(download.headers.get('cache-control')).toContain('no-store');
  expect(download.body.equals(sent)).toBe(true);

  expect((await player.call('POST', downloads(firstRelease))).status).toBe(404);
  expect((await anonymous.call('POST', downloads(firstRelease))).status).toBe(401);
  expect((await publisher.call('POST', downloads(crypto.randomUUID()))).status).toBe(404);

  // In the studio, the browser saves it as a file.
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${team.slug}/works/${work.id}` });
  await page.getByRole('tab', { name: 'Artifact', exact: true }).click();
  const [file] = await Promise.all([page.waitForEvent('download'), page.getByTestId('download-release').first().click()]);
  expect(file.suggestedFilename()).toBe(name);
  expect(readFileSync((await file.path())!).equals(sent)).toBe(true);
  await context.close();
});

test('a release that stops being active shows when it will be removed', async ({ browser }) => {
  const next = await publisher.ready(team.id, await nextVersion(work, `retention-${RUN}`));
  // Once the new release is the active one, the first one is inactive from now.
  await publisher.activate(team.id, work.id, next.releaseId);
  const notice = await retention();
  expect(notice.builds).toBeNull();
  expect(notice.releases.map((r) => r.releaseId)).toEqual([firstRelease]);
  const days = (Date.parse(notice.releases[0]!.removeAt) - Date.now()) / DAY;
  expect(days).toBeGreaterThan(29.9);
  expect(days).toBeLessThanOrEqual(30.01);

  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${team.slug}/works/${work.id}` });
  await page.getByRole('tab', { name: 'Artifact', exact: true }).click();
  await expect(page.getByTestId('release-removal')).toHaveCount(1);
  await expect(page.getByTestId('release-removal')).toContainText(/or for good once you\s+choose it/);
  await expect(page.getByTestId('retention-notice')).toHaveCount(0);
  await context.close();
});

test('when the publishing right ends, the studio gives the date the builds go, and versions still download', async ({ browser }) => {
  await setPublishing(team.id, false);
  try {
    const notice = await retention();
    expect(notice.builds?.reason).toBe('publishing-ended');
    const days = (Date.parse(notice.builds!.removeAt) - Date.now()) / DAY;
    expect(days).toBeGreaterThan(29.9);
    expect(days).toBeLessThanOrEqual(30.01);

    const { context, page } = await signIn(browser, 'publisher', { path: `/w/${team.slug}/works/${work.id}` });
    const banner = page.getByTestId('retention-notice');
    await expect(banner).toContainText('publishing access has ended');
    await expect(banner.getByTestId('retention-date')).toContainText(String(new Date(notice.builds!.removeAt).getFullYear()));
    await context.close();

    // The export needs no publishing right.
    expect((await publisher.call('POST', downloads(firstRelease))).status).toBe(200);
  } finally {
    await setPublishing(team.id, true);
  }
  expect((await retention()).builds).toBeNull();
});
