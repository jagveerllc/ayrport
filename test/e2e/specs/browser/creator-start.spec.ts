import AxeBuilder from '@axe-core/playwright';
import { expect, test } from '@playwright/test';
import { config, signedIn, workBy } from '../../lib/browser-app.ts';

test('a phone creator can preview a starter before spending a slot, edit it and return to the draft', async ({ page, context }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await signedIn(context);
  const base = '/api/workspaces/team/games';
  const api = base + '/p-1';
  const work = { author: 'Arcade', language: 'en', minutes: 0, narrated: false, credits: '', license: '', process: '', accessibility: [] };
  const item = {
    id: 'p-1', workspaceId: 'team', kind: 'poem', title: 'Paper Boats', slug: 'paper-boats', description: '', work,
    audience: 'Private', isPublished: false, isHidden: false, hasValidatedRelease: false, activeReleaseId: null,
    stateToken: 'first', metadataRevision: 1, liveMetadataRevision: 1, contentNotes: '', tags: [],
  };
  let creates = 0;
  let sent = 0;
  let draft: { content: unknown; revision: string; releaseId: null } | null = null;
  const responses: Record<string, unknown> = {
    '/api/config': config({ kinds: ['poem'] }),
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    '/api/workspaces/team/usage': { games: 0, publishedGames: 0, retainedBytes: 0, deliveredBytesThisMonth: 0, limits: {} },
    [base]: { items: [], nextCursor: null, total: 0 },
    [api]: item,
    [api + '/retention']: { releases: [] },
  };
  await context.route('**/api/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() === 'POST' && path === base) {
      creates++;
      expect(request.headers()['idempotency-key']).toBeTruthy();
      draft = { content: request.postDataJSON().initialDraft, releaseId: null, revision: 'starter' };
      return route.fulfill({ status: 201, json: item });
    }
    if (path === api + '/draft/suggestions') {
      if (request.method() === 'GET') {
        return route.fulfill({ json: { enabled: true, actions: ['rewrite'], provider: 'Test', notice: 'pilot', disclosure: 'Local fixture only' } });
      }
      sent++;
      expect(request.postDataJSON().notice).toBe('pilot');
      const { requestId, action, start, end } = request.postDataJSON();
      expect({ action, start, end }).toEqual({ action: 'rewrite', start: 0, end: 10 });
      return route.fulfill({ json: { requestId, action, text: 'Calm water', warnings: [] } });
    }
    if (path === api + '/draft') {
      if (request.method() === 'PUT') {
        expect(request.headers()['if-ayrport-release-revision']).toBe('0');
        draft = { content: request.postDataJSON().content, revision: 'edited', releaseId: null };
      }
      return route.fulfill({ json: draft, headers: { 'X-Ayrport-Release-Revision': '0' } });
    }
    expect(request.method()).toBe('GET');
    return route.fulfill({ json: responses[path] ?? [] });
  });
  await page.goto('/w/arcade');
  await page.getByRole('button', { name: 'Use an example' }).click();
  await page.getByRole('button', { name: /Paper Boats/ }).click();
  await expect(page.getByText(/We fold the grocery list/)).toBeVisible();
  expect(creates).toBe(0);
  await page.getByRole('button', { name: 'Use this example' }).click();
  const text = page.getByPlaceholder('Paste or write your poem');
  await expect(text).toHaveValue(/We fold/);
  const saved = page.waitForResponse(r => r.url().endsWith('/draft') && r.request().method() === 'PUT');
  await text.fill('First line\n    second line');
  await saved;
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(page.getByRole('dialog')).toContainText('second line');
  await page.getByRole('button', { name: 'Back to editing' }).click();
  await expect(text).toBeFocused();
  await page.reload();
  await expect(text).toHaveValue('First line\n    second line');
  expect(creates).toBe(1);
  await text.evaluate((field: HTMLTextAreaElement) => field.setSelectionRange(0, 10));
  await page.getByRole('button', { name: 'Ask', exact: true }).click();
  await expect(page.getByText('Local fixture only', { exact: false })).toBeVisible();
  await page.getByPlaceholder('Describe the mood or change you want').fill('Give it a quiet rhythm');
  expect(sent).toBe(0);
  await page.getByRole('button', { name: 'Send request' }).click();
  const apply = page.getByRole('button', { name: 'Apply changes' });
  await expect(apply).toBeEnabled();
  expect(sent).toBe(1);
  await expect(text).toHaveValue('First line\n    second line');
  await apply.click();
  await expect(text).toHaveValue('Calm water\n    second line');
  await page.getByRole('button', { name: 'Undo suggestion' }).click();
  await expect(text).toHaveValue('First line\n    second line');
  await page.reload();
  await expect(text).toHaveValue('First line\n    second line');
  expect(sent).toBe(1);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
});

test('a phone creator can reopen an untouched downhill course and then edit it by keyboard', async ({ page, context }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await signedIn(context);
  const games = '/api/workspaces/team/games';
  const base = games + '/g-1';
  const instance = config();
  const responses: Record<string, unknown> = {
    '/api/config': { ...instance, settings: { ...instance.settings, projectsEnabled: true } },
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    '/api/workspaces/team/usage': { games: 0, publishedGames: 0, retainedBytes: 0, deliveredBytesThisMonth: 0, limits: {} },
    [games]: { items: [], nextCursor: null, total: 0 },
    [base]: { id: 'g-1', workspaceId: 'team', kind: 'game', title: 'Ember Pass', activeReleaseId: null },
    [base + '/draft/suggestions']: { enabled: false },
  };
  let draft: unknown = null;
  let edits = 0;
  await context.route('**/api/**', route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    if (request.method() === 'POST' && path === games) {
      expect(request.headers()['idempotency-key']).toBeTruthy();
      const { initialDraft } = request.postDataJSON();
      expect(initialDraft.kit).toBe('ember-v1');
      draft = { content: initialDraft, revision: 'starter', releaseId: null, files: [], releaseRevision: '0' };
      return route.fulfill({ status: 201, json: responses[base] });
    }
    if (path === base + '/draft') {
      if (request.method() === 'PUT') {
        edits++;
        expect(request.postDataJSON().revision).toBe('starter');
        expect(request.postDataJSON().content.kit).toBe('ember-v1');
        draft = { ...request.postDataJSON(), revision: 'saved', releaseId: null };
      }
      return route.fulfill({ json: draft, headers: { 'X-Ayrport-Release-Revision': '0' } });
    }
    expect(request.method()).toBe('GET');
    return route.fulfill({ json: responses[path] ?? [] });
  });
  await page.goto('/w/arcade');
  await page.getByRole('button', { name: 'Build in Studio' }).click();
  await page.getByRole('button', { name: /Ember Pass/ }).click();
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(page).toHaveURL(/\/games\/g-1\/design$/);
  const checkpoint = page.getByRole('button', { name: /flag-1/ });
  await expect(checkpoint).toHaveAccessibleName(/110 m/);
  await page.reload();
  await expect(checkpoint).toHaveAccessibleName(/110 m/);
  expect(edits).toBe(0);
  const saved = page.waitForResponse(r => r.url().endsWith('/draft') && r.request().method() === 'PUT');
  await checkpoint.press('Shift+ArrowDown');
  await expect(checkpoint).toBeFocused();
  await saved;
  await page.reload();
  await expect(checkpoint).toHaveAccessibleName(/115 m/);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
});

test('applying a timed scene rewrite saves the review requirement across reloads', async ({ page, context }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await signedIn(context);
  const base = '/api/workspaces/team/games/s-1';
  const path = base + '/draft';
  const responses: Record<string, unknown> = {
    '/api/config': config({ kinds: ['story'] }),
    '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
    [base]: { id: 's-1', workspaceId: 'team', kind: 'story', slug: 'summit', title: 'Summit', work: { language: 'en' } },
    [base + '/releases']: [],
  };
  const scene = {
    id: 'view', title: 'Overlook', description: '', text: 'We climbed.', captions: '',
    paragraphIds: ['climb'], paragraphCueSeconds: [0], durationSeconds: 5, next: '-', choices: [],
  };
  const story = { formatVersion: 1, id: 'summit', title: 'Summit', language: 'en', scenes: [scene], excerpts: [] };
  let content = { story, files: {} };
  let revision = 1;
  await context.route('**/api/**', route => {
    const request = route.request();
    const endpoint = new URL(request.url()).pathname;
    if (endpoint === path + '/suggestions') {
      if (request.method() === 'GET')
        return route.fulfill({ json: { enabled: true, actions: ['scene'], provider: 'Test', notice: 'pilot', disclosure: 'Local fixture' } });
      const { action, requestId, sceneId } = request.postDataJSON();
      expect({ action, sceneId }).toEqual({ action: 'scene', sceneId: scene.id });
      return route.fulfill({ json: { action, requestId, text: 'At last, the summit.', warnings: [] } });
    }
    if (endpoint === path) {
      if (request.method() === 'PUT') {
        expect(request.postDataJSON().revision).toBe(String(revision));
        content = request.postDataJSON().content;
        revision++;
      }
      return route.fulfill({ json: { content, revision: String(revision), files: [], releaseId: null }, headers: { 'X-Ayrport-Release-Revision': '0' } });
    }
    expect(request.method()).toBe('GET');
    return route.fulfill({ json: responses[endpoint] ?? [] });
  });
  await page.goto('/w/arcade/games/s-1/write');
  await page.getByRole('button', { name: 'Ask', exact: true }).click();
  await page.getByRole('button', { name: 'Send request' }).click();
  await page.getByRole('button', { name: 'Apply changes' }).click();
  await expect(page.locator('#scene-text')).toHaveValue('At last, the summit.');
  expect(content.story.scenes[0]).toMatchObject({ reviewParagraphs: true, paragraphIds: ['climb'], paragraphCueSeconds: [0] });
  await page.reload();
  const check = page.getByTestId('story-check');
  await expect(check).toContainText('needs a review');
  await page.getByRole('button', { name: 'I checked the paragraph matches' }).click();
  await expect(check).not.toContainText('needs a review');
  await expect.poll(() => content.story.scenes[0]).not.toHaveProperty('reviewParagraphs');
});

for (const width of [1280, 390]) {
  test(`without the authoring tools a creator names a poem, writes it and keeps the draft, at ${width} px`, async ({ page, context }) => {
    await page.setViewportSize({ width, height: 844 });
    await signedIn(context);
    const titles = '/api/workspaces/team/games';
    const api = titles + '/p-1';
    const item = {
      id: 'p-1', workspaceId: 'team', kind: 'poem', title: 'Tide', slug: 'tide', description: '', work: workBy('Arcade'),
      audience: 'Private', isPublished: false, isHidden: false, hasValidatedRelease: false, activeReleaseId: null,
      stateToken: 'first', metadataRevision: 1, liveMetadataRevision: 1, contentNotes: '', tags: [],
    };
    const passes = async () => {
      const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze();
      expect(violations.map(({ id, nodes }) => [id, nodes.map(({ html }) => html)])).toEqual([]);
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    };
    let made = false;
    let draft: { content: unknown; revision: string; releaseId: null } | null = null;
    const responses: Record<string, unknown> = {
      '/api/config': config({ kinds: ['game', 'story', 'poem'], authoring: false }),
      '/api/workspaces': [{ id: 'team', name: 'Arcade', slug: 'arcade', role: 'Owner', kind: 'Team', canPublish: true }],
      '/api/workspaces/team/usage': { games: 0, publishedGames: 0, retainedBytes: 0, deliveredBytesThisMonth: 0, limits: {} },
      [api]: item,
      [api + '/retention']: { releases: [] },
    };
    await context.route('**/api/**', async route => {
      const request = route.request();
      const path = new URL(request.url()).pathname;
      if (path === titles && request.method() === 'POST') {
        expect(request.postDataJSON()).toEqual({ title: 'Tide', kind: 'poem' });
        made = true;
        return route.fulfill({ status: 201, json: item });
      }
      if (path === titles) return route.fulfill({ json: { items: made ? [item] : [], nextCursor: null, total: +made } });
      if (path === api + '/draft') {
        if (request.method() === 'PUT') draft = { content: request.postDataJSON().content, revision: 'edited', releaseId: null };
        return route.fulfill({ status: draft ? 200 : 204, json: draft ?? undefined, headers: { 'X-Ayrport-Release-Revision': '0' } });
      }
      return route.fulfill({ json: responses[path] ?? [] });
    });

    await page.goto('/w/arcade');
    await page.getByRole('button', { name: 'poem', exact: true }).click();
    await expect(page.getByRole('group', { name: 'Starting point' })).toHaveCount(0);
    await passes();
    await page.getByLabel('Title', { exact: true }).fill('Tide');
    await page.getByRole('button', { name: 'Create draft' }).click();
    const text = page.getByPlaceholder('Paste or write your poem');
    const saved = page.waitForResponse(r => r.url().endsWith('/draft') && r.request().method() === 'PUT');
    await text.fill('Low tide');
    await saved;
    for (const tool of ['Ask', 'Preview', 'Use selected lines as excerpt'])
      await expect(page.getByRole('button', { name: tool, exact: true })).toHaveCount(0);
    await passes();
    await page.reload();
    await expect(text).toHaveValue('Low tide');
    await page.goto('/w/arcade');
    await expect(page.getByRole('link', { name: 'Manage poem' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Continue editing' })).toHaveCount(0);
  });
}
