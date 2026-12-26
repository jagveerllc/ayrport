// The story editor: a story written in the page becomes a build like any other, and any such build opens there again.
import { expect, test, type Page } from '@playwright/test';
import { Api } from '../../lib/api.ts';
import { APP, RUN } from '../../lib/env.ts';
import { unique } from '../../lib/games.ts';
import { spend } from '../../lib/pace.ts';
import { signIn } from '../../lib/session.ts';

test.describe.configure({ mode: 'serial' });

const title = `The Bell ${RUN}`;
// Blue above, dark below: the smallest picture that shows which way up it is.
const PICTURE = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAE0lEQVR42mPQiFoARAxcInJABAAYZAK9Sct/twAAAABJRU5ErkJggg==', 'base64');
let editor = '';
let storyPage = '';

/** Reads the private preview of the build the editor has just made. */
async function preview(page: Page) {
  await spend('launch', 2);
  await page.getByRole('link', { name: 'Read the private preview' }).click();
  const reader = page.frameLocator('[data-testid="story-frame"]');
  await expect(reader.locator('#passage')).toBeVisible({ timeout: 30_000 });
  return reader;
}

async function makeBuild(page: Page) {
  await spend('upload');
  await page.getByRole('button', { name: 'Make a build' }).click();
  await expect(page.getByText('The build is ready.')).toBeVisible({ timeout: 90_000 });
}

test('an editor writes a story with a picture and a choice, and reads it in the preview', async ({ browser }) => {
  const { slug } = await new Api('publisher').personal();
  const { context, page } = await signIn(browser, 'publisher', { path: `/w/${slug}` });
  await page.getByRole('button', { name: 'story', exact: true }).click();
  await page.locator('#game-title').fill(title);
  await page.locator('#game-slug').fill(unique('the-bell'));
  await page.locator('#story-author').fill('A. Writer');
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  storyPage = page.url();
  await page.getByRole('link', { name: 'Open the story editor' }).click();
  await expect(page.getByRole('heading', { name: 'Story editor' })).toBeVisible();
  editor = page.url();

  await page.getByRole('button', { name: 'Start with an empty scene' }).click();
  await page.getByLabel('Scene title').fill('At the gate');
  await page.getByLabel('Text', { exact: true }).fill('It is raining.\n\nA bell hangs by the gate.');
  await page.getByLabel('Add a picture').setInputFiles({ name: 'The gate.png', mimeType: 'image/png', buffer: PICTURE });
  await expect(page.getByTestId('scene-picture')).toBeVisible();
  await expect(page.getByTestId('story-check')).toContainText('describe the picture');
  await page.getByLabel('What the picture shows').fill('A gate in the rain.');

  await page.getByLabel('After this scene').selectOption('The reader decides');
  for (const [i, [label, name, text]] of [['Ring the bell', 'Inside', 'Somebody opens.'], ['Go home', 'The road', 'The rain stops.']].entries()) {
    if (i) await page.getByRole('navigation', { name: 'Scenes' }).getByRole('button', { name: 'At the gate' }).click();
    const choice = page.getByRole('group', { name: `Choice ${i + 1}` });
    await choice.getByRole('textbox').fill(label);
    await choice.getByLabel('Leads to').selectOption('A new scene');
    await expect(page.getByLabel('Scene title')).toBeFocused();
    await page.getByLabel('Scene title').fill(name);
    await page.getByLabel('Text', { exact: true }).fill(text);
  }
  await expect(page.getByTestId('story-check')).toContainText('Nothing is missing');

  // A reload brings the draft back, with its picture.
  await expect(page.getByTestId('draft-state')).toContainText('saved in this browser');
  await page.reload();
  await expect(page.getByTestId('scenes').getByRole('listitem')).toHaveCount(3);
  await expect(page.getByTestId('scene-picture')).toBeVisible();

  await makeBuild(page);
  const reader = await preview(page);
  await expect(reader.locator('#heading')).toHaveText(title);
  await expect(reader.locator('#passage p')).toHaveText(['It is raining.', 'A bell hangs by the gate.']);
  await expect.poll(() => reader.locator('#figure img').evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(2);
  await reader.getByRole('button', { name: 'Go home' }).click();
  await expect(reader.locator('#passage')).toHaveText('The rain stops.');
  await context.close();
});

test('another editor’s browser opens the latest build, and its change is the next one', async ({ browser }) => {
  const { context, page } = await signIn(browser, 'publisher', { path: new URL(editor).pathname });
  await expect(page.getByTestId('scenes').getByRole('listitem')).toHaveCount(3);
  await expect(page.getByLabel('Text', { exact: true })).toHaveValue('It is raining.\n\nA bell hangs by the gate.');
  await expect(page.getByTestId('scene-picture')).toBeVisible();

  await page.getByRole('navigation', { name: 'Scenes' }).getByRole('button', { name: 'The road' }).click();
  await page.getByRole('button', { name: 'Add a scene after this' }).click();
  await expect(page.getByLabel('Scene title')).toBeFocused();
  await page.getByLabel('Scene title').fill('Morning');
  await page.getByLabel('Text', { exact: true }).fill('Light.');
  await makeBuild(page);
  const reader = await preview(page);
  await reader.getByRole('button', { name: 'Go home' }).click();
  await reader.getByRole('button', { name: 'Next' }).click();
  await expect(reader.locator('#passage')).toHaveText('Light.');

  // It is a release like any other: the Studio offers to put it in front of readers.
  await page.goto(`${APP}${new URL(storyPage).pathname}#releases`);
  await expect(page.getByTestId('release-preview')).toHaveCount(1);
  await expect(page.getByText('· Active')).toBeVisible();
  await context.close();
});
