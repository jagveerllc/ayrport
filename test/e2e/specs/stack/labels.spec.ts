// Labels: a publisher picks from the instance's own (examples/labels.json), and people browse by them.
import { expect, test } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { publishingWorkspace, publishPublic, readyWork } from '../../lib/works.ts';
import { signIn } from '../../lib/session.ts';

test('a game labelled in the Studio is found by its labels, and an unknown label is refused', async ({ browser, page }) => {
  const publisher = new Api('publisher');
  const { slug } = await publisher.personal();
  const work = await readyWork(publisher, await publishingWorkspace(publisher), 'labelled-work');
  await publishPublic(publisher, work);

  const studio = await signIn(browser, 'publisher', { path: `/w/${slug}/works/${work.id}` });
  const labels = studio.page.getByTestId('studio-labels');
  await labels.getByLabel('Genre').selectOption('Puzzle');
  await labels.getByLabel('Style').selectOption('2D');
  await labels.getByLabel('Multiplayer').check();
  await studio.page.getByRole('button', { name: 'Update live listing' }).click();
  await expect.poll(async () => (await publisher.work(work.workspaceId, work.id)).labels)
    .toEqual({ genre: 'puzzle', style: '2d', multiplayer: true });
  await studio.context.close();

  await page.goto(`/artifacts?q=${encodeURIComponent(work.title)}&label=genre:puzzle&label=multiplayer:true`);
  await page.getByRole('link', { name: work.title }).first().click();
  // Its page says what kind of title it is, and leads to the others like it.
  await page.getByRole('link', { name: 'Puzzle', exact: true }).click();
  await expect(page).toHaveURL(/\/artifacts\?label=genre:puzzle$/);
  await page.goto(`/artifacts?q=${encodeURIComponent(work.title)}&label=genre:racing`);
  await expect(page.getByText('No artifacts match')).toBeVisible();
  expect((await page.request.get('/api/works?label=genre:other')).status()).toBe(400);
});
