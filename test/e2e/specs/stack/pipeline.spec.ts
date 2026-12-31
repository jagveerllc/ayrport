// Publishing from a build pipeline (docs/publishing.md): a publisher makes an API key on the API keys page and sees it
// once. The format's command, `ayrport publish`, sends a file with it, as a new version of a title that is there or as a new
// title. The key opens nothing outside its workspace, and stops working once it is revoked.
import { execFile } from 'node:child_process';
import { mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { promisify } from 'node:util';
import { expect, test } from '@playwright/test';
import { Api, type Problem, type StudioWork } from '../../lib/api.ts';
import { APP, ROOT, RUN } from '../../lib/env.ts';
import { nextVersion, publishTo, publishingWorkspace, readyWork, sampleFile, titleOf } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

/** The command from the format's repository, as the web app's packages bring it. */
const COMMAND = `${ROOT}spa/ayrport/node_modules/ayrport-command/dist/cli.js`;

const publisher = new Api('publisher');
const name = `Pipeline ${RUN}`;
let workspaceId = '';
let workspaceSlug = '';
let work: StudioWork;
let key = '';

interface Published {
  ok: boolean;
  title: string;
  version: string;
  work: string;
  release: string;
  live: boolean;
  address: string;
}

/** Runs `ayrport publish` as a pipeline would; never throws, so a spec can check a failure. */
async function publish(file: Buffer, ...options: string[]) {
  const path = join(mkdtempSync(join(tmpdir(), 'ayrport-publish-')), 'work.ayr');
  writeFileSync(path, file);
  try {
    const { stdout, stderr } = await promisify(execFile)(process.execPath, [COMMAND, 'publish', path, '--json', ...options], {
      env: { PATH: process.env['PATH'] ?? '', AYRPORT_URL: APP, AYRPORT_API_KEY: key },
      timeout: 150_000,
    });
    return { code: 0, stdout, stderr };
  } catch (error) {
    const failed = error as { code?: number; stdout?: string; stderr?: string };
    return { code: failed.code ?? -1, stdout: failed.stdout ?? '', stderr: failed.stderr ?? '' };
  }
}

const resultOf = ({ stdout }: { stdout: string }) => JSON.parse(stdout) as Published;

test.beforeAll(async () => {
  workspaceId = await publishingWorkspace(publisher);
  workspaceSlug = (await publisher.personal()).slug;
  work = await publishTo(publisher, await readyWork(publisher, workspaceId, 'pipeline-work'), 'Unlisted');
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

test('the command sends a new version with the key and makes it the active one', async () => {
  const run = await publish(await nextVersion(work, `pipeline-${RUN}`));
  expect(run.code, run.stdout + run.stderr).toBe(0);
  const result = resultOf(run);
  expect(result).toMatchObject({ ok: true, title: work.title, version: '1.1.0', work: work.id, live: true });
  expect(result.release).not.toBe(work.activeReleaseId);
  expect((await publisher.work(workspaceId, work.id)).activeReleaseId).toBe(result.release);
  expect(run.stdout + run.stderr).not.toContain(key);

  // The key opens its own workspace, and nothing about the person.
  const as = (path: string) => new Api().call<Problem>('GET', path, undefined, { Authorization: `Bearer ${key}` });
  expect((await as(`/workspaces/${workspaceId}/works`)).status).toBe(200);
  expect((await as(`/workspaces/not-${workspaceId}/works`)).status).toBe(404);
  const elsewhere = await as('/me/saves');
  expect([elsewhere.status, elsewhere.json.code]).toEqual([403, 'insufficient-scope']);
});

test('a file with an id of its own becomes a new title, which everybody can open when the command says so', async () => {
  const run = await publish(await sampleFile({ title: titleOf('pipeline-new') }), '--to', 'unlisted');
  expect(run.code, run.stdout + run.stderr).toBe(0);
  const result = resultOf(run);
  expect(result.work).not.toBe(work.id);
  expect(result.address).toBe(`${APP}/artifacts/${result.work}`);
  expect((await new Api().call('GET', `/works/${result.work}`)).status).toBe(200);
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

  const run = await publish(await nextVersion(work, `revoked-${RUN}`));
  expect([run.code, run.stdout]).toEqual([2, '']);
  expect(run.stderr).toContain('doesn\'t know this key');
});
