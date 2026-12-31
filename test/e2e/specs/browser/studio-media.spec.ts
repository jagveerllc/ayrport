// Pictures and voices in Studio, from the box to the work and back. The server's half has tests of its own (AskMediaTests).
import { createHash } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';
import { expectAccessible } from '../../lib/axe.ts';
import { launchOf, serveWorks, workPage } from '../../lib/ayr.ts';
import { config, signedIn } from '../../lib/browser-app.ts';
import { screenshot } from '../../lib/images.ts';

const id = '00000000-0000-4000-8000-000000000001';
const base = '/api/workspaces/team/works/' + id;
const drawn = Buffer.from(screenshot());
const sha256 = createHash('sha256').update(drawn).digest('hex');
const price = { model: 'pictures', about: 0.03, most: 0.12 };
const contents = {
  format: '0.9', id: 'org.example.snow', version: '1.0.0', title: 'Snow', description: 'A fox in the snow.', language: 'en',
  creators: [{ name: 'Ada' }], entry: 'index.html',
};
type File = { path: string; text?: string; sha256?: string };

async function studio(page: Page) {
  await signedIn(page);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const site = config();
  const work = {
    id, workspaceId: 'team', slug: 'snow', title: 'Snow', description: 'A fox in the snow.', audience: 'Private', isPublished: false,
    isHidden: false, hasVersion: false, content: { audience: 'unknown', notes: [] }, stateToken: 'first',
  };
  const draft = {
    revision: 'r1', releaseId: null,
    content: { files: [
      { path: 'ayr.json', text: JSON.stringify(contents, null, 2) },
      { path: 'index.html', text: '<!doctype html><html lang="en"><title>Snow</title><h1>Snow</h1></html>' },
    ] as File[] },
  };
  const asks: Record<string, unknown>[] = [];
  const responses: Record<string, unknown> = {
    '/api/config': { ...site, settings: {
      ...site.settings, projectsEnabled: true, artifactStudioEnabled: true,
      ai: { models: [{ id: 'plain', name: 'Plain', usageMultiplier: 1, default: true }] },
    } },
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    '/api/workspaces/team/works': { items: [work], nextCursor: null, total: 1 },
    [base]: work,
    [base + '/builds']: { ...launchOf('https://t-snow.works.example.test'), releaseId: null },
  };
  await page.route('**/api/**', async (route) => {
    const { pathname } = new URL(route.request().url());
    const method = route.request().method();
    if (pathname === base + '/draft') {
      if (method === 'PUT') {
        draft.content = route.request().postDataJSON().content;
        draft.revision += '+';
      }
      return route.fulfill({ json: draft, headers: { 'X-Ayrport-Release-Revision': '0' } });
    }
    // What the model made is on the server already, so the page has nothing to send.
    if (pathname === base + '/draft/files') return route.fulfill({ json: { missing: [] } });
    if (pathname.startsWith(base + '/draft/files/')) return route.fulfill({ contentType: 'image/png', body: drawn });
    if (pathname === base + '/draft/asks') {
      if (method === 'GET') return route.fulfill({ json: {
        enabled: true, plays: true, plan: [price], make: [price], change: [{ ...price, model: 'plain' }],
        picture: price, styles: { ...price, about: 0.09, most: 0.3 }, voice: { ...price, about: 0.001, aboutEach: 0.02, mostEach: 0.05 },
        voices: [{ name: 'Kore', sounds: 'Firm', higher: true }, { name: 'Puck', sounds: 'Upbeat', higher: false }],
        asks: asks.map((ask) => ({ ask, costUsd: 0.027 })),
      } });
      const { kind, brief, picture } = route.request().postDataJSON();
      const ask = {
        id: 'a' + (asks.length + 1), kind, state: 'Working', step: 'Writing', brief, model: 'pictures', note: null, code: null, question: null,
        files: [], test: null, outcome: null, picture, createdAt: '2026-12-31T10:00:00Z', endedAt: null,
      };
      asks.push({
        ...ask, state: 'Ready', step: null, note: '', endedAt: '2026-12-31T10:00:14Z',
        made: (picture.styles ? ['Soft watercolor', 'Paper cut-out', 'Ink and shadow'] : [null]).map((style, i) => ({
          sha256: i === 0 ? sha256 : String(i).repeat(64), type: 'image/png', bytes: drawn.length, name: 'sleeping-fox.png',
          description: 'A fox sleeps under a street lamp while it snows.', style, before: null,
        })),
      });
      return route.fulfill({ status: 202, json: ask });
    }
    if (pathname.startsWith(base + '/draft/asks/')) return route.fulfill({ json: { ask: asks.at(-1), costUsd: 0.027, changes: [] } });
    return route.fulfill({ json: responses[pathname] ?? [] });
  });
  await serveWorks(page, 'https://*.works.example.test', workPage('player.ready();', '<h1>Snow</h1>'));
  await page.goto('/w/arcade/works/' + id);
  await page.getByRole('button', { name: 'Ask', exact: true }).click();
  return { draft, list: () => JSON.parse(draft.content.files.find(({ path }) => path === 'ayr.json')!.text!) };
}

test('a picture is looked at, goes into the work with its mark, and comes out again', async ({ page }, info) => {
  const { draft, list } = await studio(page);
  await page.getByRole('button', { name: 'Picture', exact: true }).click();
  await page.getByLabel('What should it show?').fill('A fox asleep under a street lamp.');
  await expectAccessible(page, 'the form for a picture');
  await page.screenshot({ path: info.outputPath('form.png'), fullPage: true });
  await page.getByRole('button', { name: 'Draw three, about 9¢' }).click();
  const made = page.getByRole('list', { name: 'What the AI model made' });
  await expect(made.getByRole('img')).toHaveCount(1);
  expect(draft.content.files).toHaveLength(2);
  await made.getByRole('button', { name: /^Look closer ?: Soft watercolor/ }).click();
  const closer = page.getByRole('dialog', { name: 'Soft watercolor' });
  await expect(closer.getByRole('img', { name: /A fox sleeps/ })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(closer).toBeHidden();

  await made.getByRole('button', { name: /^Use this picture ?: Soft watercolor/ }).click();
  await expect(made.getByTestId('made-place')).toContainText('In the work as pictures/sleeping-fox.png.');
  await expectAccessible(page, 'a picture that is in the work');
  await page.screenshot({ path: info.outputPath('used.png'), fullPage: true });
  await expect.poll(() => list().files).toEqual([{
    path: 'pictures/sleeping-fox.png', description: 'A fox sleeps under a street lamp while it snows.',
    digitalSourceType: 'trainedAlgorithmicMedia',
  }]);
  await made.getByRole('button', { name: 'Say where it goes' }).click();
  await expect(page.getByLabel('What should change?')).toBeFocused();
  await expect(page.getByLabel('What should change?')).toHaveValue('Show pictures/sleeping-fox.png where it fits best.');

  await made.getByRole('button', { name: /^Undo/ }).click();
  await expect(made.getByTestId('made-place')).toBeHidden();
  await expect.poll(() => draft.content.files.map(({ path }) => path)).toEqual(['ayr.json', 'index.html']);
});

test('the forms for pictures and voices fit on a phone', async ({ page }, info) => {
  await page.setViewportSize({ width: 320, height: 720 });
  await studio(page);
  for (const [name, field] of [['Picture', 'What should it show?'], ['Voice', 'What should it say?']] as const) {
    await page.getByRole('button', { name, exact: true }).click();
    await page.getByLabel(field).fill('The snow had stopped.');
    await expectAccessible(page, name);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
    await page.screenshot({ path: info.outputPath(name + '.png'), fullPage: true });
  }
});
