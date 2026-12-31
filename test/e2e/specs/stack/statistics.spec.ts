// A creator's statistics (docs/contracts.md, "Plays"): a player opens a work from its card on another site, plays, and
// leaves. Its studio says where they came from, how long they played, on what, and where a script failed. A poem is written in
// two browsers, and counts who read it.
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP } from '../../lib/env.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { spend } from '../../lib/pace.ts';
import { workFrame } from '../../lib/player.ts';
import { signIn, visitor } from '../../lib/session.ts';
import { publishPoem } from '../../lib/poems.ts';

interface Stats {
  plays: number;
  playTime: { plays: number; medianSeconds: number } | null;
  sources: { name: string | null; plays: number }[];
  devices: { name: string | null; plays: number }[];
  errors: { type: string; file: string; line: number; column: number; plays: number }[];
}

const publisher = new Api('publisher');

test('a play from the card on another site reaches the studio, with its time and its script error', async ({ browser }) => {
  const work = await publishPublic(publisher, await readyWork(publisher, await publishingWorkspace(publisher), 'statistics'));
  const { context, page } = await visitor(browser);
  await page.goto(`${APP}/api/pages/titles/${work.id}/card`);
  const [title] = await Promise.all([context.waitForEvent('page'), page.getByRole('link').click()]);
  await expect(title.getByRole('heading', { name: work.title, level: 1 })).toBeVisible();
  await spend('launch', 2);
  await title.getByRole('link', { name: 'Play', exact: true }).click();
  const frame = workFrame(title);
  await expect(frame.locator('#rocket')).toBeVisible({ timeout: 30_000 });
  await frame.locator('body').evaluate((body) => {
    const view = body.ownerDocument.defaultView!;
    view.dispatchEvent(new ErrorEvent('error', {
      error: new TypeError('what the player typed'), filename: `${view.location.origin}/game.js`, lineno: 12, colno: 4,
    }));
  });
  await title.waitForTimeout(1500);
  await title.goto(`${APP}/artifacts`);

  const stats = () => publisher.get<Stats>(`/workspaces/${work.workspaceId}/works/${work.id}/stats`);
  await expect.poll(async () => (await stats()).errors, { timeout: 15_000 }).toEqual([
    expect.objectContaining({ type: 'TypeError', file: 'game.js', line: 12, column: 4, plays: 1 }),
  ]);
  const { plays, playTime, sources, devices } = await stats();
  expect([plays, sources, devices]).toEqual([1, [{ name: 'embed', plays: 1 }], [{ name: 'computer', plays: 1 }]]);
  expect(playTime!.medianSeconds).toBeGreaterThanOrEqual(1);
  await context.close();

  const studio = await signIn(browser, 'publisher', { path: `/w/${(await publisher.personal()).slug}/works/${work.id}` });
  await studio.page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(studio.page.getByTestId('plays-sources')).toContainText('Your card on another site');
  await expect(studio.page.getByTestId('plays-errors')).toContainText('TypeError in game.js:12:4');
  await expect(studio.page.locator('body')).not.toContainText('what the player typed');
  await studio.context.close();
});

test('a poem goes on in another browser as a draft, and its studio counts who reads it', async ({ browser }) => {
  const workspaceId = await publishingWorkspace(publisher);
  const { work: poem, contents, files } = await publishPoem(publisher, workspaceId, 'statistics-poem');
  const { slug } = await publisher.personal();
  const path = `/w/${slug}/works/${poem.id}`;
  const base = `/workspaces/${workspaceId}/works/${poem.id}`;
  const draft = await publisher.call('GET', base + '/draft');
  expect(draft.status).toBe(204);
  const project = { kit: 'artifact-v1', recipe: 'static-v1', files: Object.entries({ ...files, 'ayr.json': JSON.stringify({ ...contents, id: poem.fileId }) }).map(([path, text]) => ({ path, text })) };
  await publisher.ok('PUT', base + '/draft', { content: project, files: [] },
    { 'If-Ayrport-Release-Revision': draft.headers.get('X-Ayrport-Release-Revision')! });

  const first = await signIn(browser, 'publisher', { path: path + '/edit' });
  const updated = '<main><pre>The waves turn\n  and turn</pre></main>';
  await first.page.getByLabel('Edit index.html', { exact: true }).fill(updated);
  await first.page.getByRole('button', { name: 'Save draft', exact: true }).click();
  await expect(first.page.getByText('Saved', { exact: true })).toBeVisible();
  await first.context.close();
  const second = await signIn(browser, 'publisher', { path: path + '/edit' });
  await expect(second.page.getByLabel('Edit index.html', { exact: true })).toHaveValue(updated);

  // The public player always sees the active release, even while the creator edits a newer draft.
  const { context, page } = await visitor(browser);
  await page.goto(`${APP}/u/${slug}/${poem.slug}/open`, { referer: 'https://example.org/links' });
  await expect(workFrame(page).locator('pre')).toHaveText('The waves turn below the pier.', { timeout: 30_000 });
  const stats = () => publisher.get<Stats>(`/workspaces/${workspaceId}/works/${poem.id}/stats`);
  // The initial launch increments plays before the player reports the device.
  await page.goto(APP + '/artifacts');
  await expect.poll(stats, { timeout: 30_000 }).toMatchObject({
    plays: 1, devices: [{ name: 'computer', plays: 1 }],
  });
  await context.close();

  await second.page.goto(APP + path);
  await second.page.getByRole('tab', { name: 'Statistics' }).click();
  await expect(second.page.getByTestId('plays-sources')).toBeVisible();
  await second.context.close();
});
