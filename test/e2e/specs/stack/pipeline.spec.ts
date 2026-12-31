// Publishing from a build pipeline (docs/publishing.md): a publisher makes an API key on the API keys page and sees it
// once. The SDK's upload script uploads a release with it, gives it a version and notes and makes it active. The key
// opens nothing outside its workspace, and stops working once it is revoked.
import { execFile } from 'node:child_process';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify } from 'node:util';
import { expect, test } from '@playwright/test';
import { Api, type Problem, type StudioWork } from '../../lib/api.ts';
import { APP, ROOT, RUN } from '../../lib/env.ts';
import { markedZip, publishingWorkspace, readyWork } from '../../lib/works.ts';
import { spend } from '../../lib/pace.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const publisher = new Api('publisher');
const name = `Pipeline ${RUN}`;
let workspaceId = '';
let workspaceSlug = '';
let work: StudioWork;
let key = '';
let zipPath = '';
let notesPath = '';

/** Runs sdk/upload/ayrport-upload.mjs as a pipeline would; never throws, so a spec can check a failure. */
async function uploadScript(...args: string[]) {
  await spend('upload');
  try {
    const { stdout, stderr } = await promisify(execFile)(
      process.execPath,
      [`${ROOT}sdk/upload/ayrport-upload.mjs`, '--url', APP, '--game', work.id, ...args, zipPath],
      { env: { PATH: process.env['PATH'] ?? '', AYRPORT_API_KEY: key }, timeout: 150_000 }
    );
    return { code: 0, stdout, stderr };
  } catch (error) {
    const failed = error as { code?: number; stdout?: string; stderr?: string };
    return { code: failed.code ?? -1, stdout: failed.stdout ?? '', stderr: failed.stderr ?? '' };
  }
}

test.beforeAll(async () => {
  workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  work = await readyWork(publisher, workspaceId, 'pipeline-work');
  const folder = mkdtempSync(join(tmpdir(), 'ayrport-upload-'));
  zipPath = join(folder, 'game.zip');
  writeFileSync(zipPath, markedZip(`pipeline-${RUN}`));
  notesPath = join(folder, 'notes.md');
  writeFileSync(notesPath, 'Built by the pipeline.\r\n- Faster loading\r\n');
});

test('a publisher makes an API key and sees it only once', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: '/settings/api-keys' });
  // They may be in several workspaces. A key belongs to one.
  const chooser = page.getByTestId('api-key-workspace');
  await expect(page.getByTestId('api-keys')).toBeVisible();
  if (await chooser.isVisible()) await chooser.selectOption(workspaceSlug);
  await page.getByTestId('new-api-key').click();
  await page.getByTestId('api-key-name').fill(name);
  await page.getByTestId('api-key-permission-ayrport.write').check();
  await page.getByTestId('api-key-permission-ayrport.publish').check();
  await page.getByTestId('create-api-key').click();
  key = await page.getByTestId('api-key-value').inputValue();
  expect(key).toMatch(/^ayrport_pat_[A-Za-z0-9_-]{43}$/);

  await page.getByTestId('done-api-key').click();
  await page.reload();
  const row = page.getByTestId('api-key-row').filter({ hasText: name });
  await expect(row).toContainText('Never used');
  expect(await page.content()).not.toContain(key);
  await context.close();
});

test('the upload script sends a release with the key, names it and makes it the active one', async () => {
  const run = await uploadScript('--version', `ci-${RUN}`, '--notes-file', notesPath, '--activate');
  expect(run.code, run.stderr).toBe(0);
  const result = JSON.parse(run.stdout.trim()) as { uploadId: string; releaseId: string; activated: boolean };
  expect(result.activated).toBe(true);
  expect(result.releaseId).not.toBe(work.activeReleaseId);
  expect((await publisher.work(workspaceId, work.id)).activeReleaseId).toBe(result.releaseId);
  const release = (await publisher.releases(workspaceId, work.id)).find((r) => r.id === result.releaseId);
  expect([release?.version, release?.notes]).toEqual([`ci-${RUN}`, 'Built by the pipeline.\n- Faster loading']);

  // The key opens its own workspace, and nothing about the person.
  const as = (path: string) => new Api().call<Problem>('GET', path, undefined, { Authorization: `Bearer ${key}` });
  expect((await as(`/workspaces/${workspaceId}/works`)).status).toBe(200);
  expect((await as(`/workspaces/not-${workspaceId}/works`)).status).toBe(404);
  const elsewhere = await as('/me/saves');
  expect([elsewhere.status, elsewhere.json.code]).toEqual([403, 'insufficient-scope']);
});

test('a revoked key stops working at once', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: '/settings/api-keys' });
  const chooser = page.getByTestId('api-key-workspace');
  await expect(page.getByTestId('api-keys')).toBeVisible();
  if (await chooser.isVisible()) await chooser.selectOption(workspaceSlug);
  const row = page.getByTestId('api-key-row').filter({ hasText: name });
  await expect(row).toContainText('Last used');
  await row.getByTestId('revoke-api-key').click();
  await page.getByRole('alertdialog').getByRole('button', { name: /Revoke/ }).click();
  await expect(row).toHaveCount(0);
  await context.close();

  const run = await uploadScript();
  expect([run.code, run.stdout]).toEqual([1, '']);
  expect(run.stderr).toContain('It was revoked');
});
