// The operator's labels sort the catalogs, and an instance shows nothing of the kinds it doesn't have.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';

const story = (id: string, title: string, labels: Record<string, string | boolean>) => ({
  id, slug: id, title, description: 'A story.', kind: 'story', labels,
  story: { author: 'Mia', language: 'en', minutes: 6, credits: '', narrated: false, accessibility: [] },
});
const stories = [
  story('siege', 'The Siege', { 'story-type': 'historical-fiction', style: 'illustrated', 'audience-participation': true }),
  story('fifth', 'The Fifth Ship', { 'story-type': 'myths-and-epics', style: 'motion-comic', 'audience-participation': false }),
];

async function open(page: Page, instance: Parameters<typeof config>[0]) {
  const lists: URLSearchParams[] = [];
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/config') return route.fulfill({ json: config(instance) });
    if (url.pathname === '/api/stories') {
      const wanted = url.searchParams.getAll('label');
      lists.push(url.searchParams);
      const items = stories.filter(({ labels }) =>
        wanted.every((label) => Object.entries(labels).some(([type, value]) => label === `${type}:${value}`)));
      return route.fulfill({ json: { items, nextCursor: null } });
    }
    const item = stories.find(({ id }) => url.pathname === `/api/stories/${id}`);
    if (item) return route.fulfill({ json: item });
    return route.fulfill({ json: url.pathname === '/api/workspaces' ? [] : { items: [], nextCursor: null } });
  });
  return lists;
}

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa']).analyze();
  expect(violations).toEqual([]);
}

test('the operator’s labels filter the catalog, stand in its address and lead from a title to others like it', async ({ page }) => {
  const lists = await open(page, { kinds: ['game', 'story'] });
  await page.goto('/stories');
  const types = page.getByTestId('label-buttons');
  await types.getByRole('button', { name: 'Myths & epics' }).click();
  await expect(page).toHaveURL(/\/stories\?label=story-type:myths-and-epics$/);
  await expect(page.getByRole('link', { name: /The Fifth Ship/ }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: /The Siege/ })).toHaveCount(0);
  await types.getByRole('button', { name: 'All', exact: true }).click();
  await page.getByRole('button', { name: 'Filters' }).click();
  await page.getByLabel('Style').selectOption('Illustrated');
  await page.getByLabel('Audience participation').selectOption('Yes');
  await expect(page).toHaveURL(/label=style:illustrated&label=audience-participation:true$/);
  await expect.poll(() => lists.at(-1)!.getAll('label')).toEqual(['style:illustrated', 'audience-participation:true']);

  await page.getByRole('link', { name: /The Siege/ }).first().click();
  const labels = page.getByTestId('labels');
  await expect(labels.getByRole('link')).toHaveText(['Historical fiction', 'Illustrated', 'Audience participation']);
  await passesAxe(page);
  await labels.getByRole('link', { name: 'Historical fiction' }).click();
  await expect(types.getByRole('button', { name: 'Historical fiction' })).toHaveAttribute('aria-pressed', 'true');
  await passesAxe(page);
});

test('without labels the catalog has no filters for them', async ({ page }) => {
  await open(page, { kinds: ['story'], labeled: false });
  await page.goto('/stories?label=style:illustrated');
  await expect(page.getByRole('link', { name: /The Fifth Ship/ }).first()).toBeVisible();
  await expect(page.getByTestId('label-buttons')).toHaveCount(0);
  await expect(page.getByLabel('Style')).toHaveCount(0);
});

test('an instance of poems opens on them and mentions no games or stories', async ({ page }) => {
  await open(page, { kinds: ['poem'] });
  await page.goto('/');
  await expect(page).toHaveURL(/\/poetry$/);
  await expect(page.getByTestId('label-form')).toBeAttached();
  await expect(page.locator('body')).not.toContainText(/game|stories|story|play/i);
  await page.goto('/games');
  await expect(page.locator('main')).not.toContainText(/Search games/);
});
