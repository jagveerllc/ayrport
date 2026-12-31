// Operator-defined labels filter the shared artifact catalog.
import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { config } from '../../lib/browser-app.ts';

const artifact = (id: string, title: string, labels: Record<string, string | boolean>) => ({
  id, slug: id, title, description: 'A story.', kind: 'game', labels,
  artifact: { action: 'read', categories: ['story'] },
});
const artifacts = [
  artifact('siege', 'The Siege', { genre: 'strategy', style: '3d', multiplayer: true }),
  artifact('fifth', 'The Fifth Ship', { genre: 'adventure', style: '2d', multiplayer: false }),
];

async function open(page: Page, instance: Parameters<typeof config>[0]) {
  const lists: URLSearchParams[] = [];
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/config') return route.fulfill({ json: config(instance) });
    if (url.pathname === '/api/jams') return route.fulfill({ json: { items: [], canManage: false } });
    if (url.pathname === '/api/explore/daily') return route.fulfill({ json: { day: '2026-12-20', challenge: null } });
    if (url.pathname === '/api/games') {
      const wanted = url.searchParams.getAll('label');
      lists.push(url.searchParams);
      const items = artifacts.filter(({ labels }) =>
        wanted.every((label) => Object.entries(labels).some(([type, value]) => label === `${type}:${value}`)));
      return route.fulfill({ json: { items, nextCursor: null } });
    }
    const item = artifacts.find(({ id }) => url.pathname === `/api/games/${id}`);
    if (item) return route.fulfill({ json: item });
    if (url.pathname.endsWith('/achievements')) return route.fulfill({ json: { total: 0, achievements: [] } });
    if (url.pathname.endsWith('/comments')) return route.fulfill({ json: { items: [], comments: 0, enabled: false } });
    return route.fulfill({ json: [] });
  });
  return lists;
}

async function passesAxe(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa']).analyze();
  expect(violations).toEqual([]);
}

test('the operator’s labels filter the catalog, stand in its address and lead from a title to others like it', async ({ page }) => {
  const lists = await open(page, {});
  await page.goto('/artifacts');
  const types = page.getByTestId('label-buttons');
  await types.getByRole('button', { name: 'Adventure' }).click();
  await expect(page).toHaveURL(/\/artifacts\?label=genre:adventure$/);
  await expect(page.getByRole('link', { name: /The Fifth Ship/ }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: /The Siege/ })).toHaveCount(0);
  await types.getByRole('button', { name: 'All', exact: true }).click();
  await page.getByRole('button', { name: 'Filters' }).click();
  await page.getByLabel('Style').selectOption('3D');
  await page.getByLabel('Multiplayer').selectOption('Yes');
  await expect(page).toHaveURL(/label=style:3d&label=multiplayer:true$/);
  await expect.poll(() => lists.at(-1)!.getAll('label')).toEqual(['style:3d', 'multiplayer:true']);

  await page.getByRole('link', { name: /The Siege/ }).first().click();
  const labels = page.getByTestId('game-tags');
  await expect(labels.getByRole('link')).toHaveText(['Story', '3D', 'Multiplayer']);
  await passesAxe(page);
  await page.getByRole('link', { name: 'Strategy' }).click();
  await expect(types.getByRole('button', { name: 'Strategy' })).toHaveAttribute('aria-pressed', 'true');
  await passesAxe(page);
});

test('without labels the catalog has no filters for them', async ({ page }) => {
  await open(page, { labeled: false });
  await page.goto('/artifacts?label=style:3d');
  await expect(page.getByRole('link', { name: /The Fifth Ship/ }).first()).toBeVisible();
  await expect(page.getByTestId('label-buttons')).toHaveCount(0);
  await expect(page.getByLabel('Style')).toHaveCount(0);
});
