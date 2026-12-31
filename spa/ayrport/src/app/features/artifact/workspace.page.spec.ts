import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AuthService } from '@jagveerllc/platform/auth';
import { expect, it, vi } from 'vitest';
import { Instance } from '@/core/instance';
import { provideTestInstance } from '@/core/instance.testing';
import { UnsavedChanges } from '@jagveerllc/platform/ui';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { testWorkspace } from '@/core/workspaces/workspace.testing';
import { ArtifactWorkspacePage } from './workspace.page';

async function openWorkspace(recipe = 'static-v1') {
  const workspace = testWorkspace({ id: 'studio' });
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: 'editor/:gameId', component: ArtifactWorkspacePage }]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance(),
      { provide: Instance, useValue: { managedBuilds: true } },
      { provide: AuthService, useValue: { userId: () => 'editor' } },
      { provide: WorkspaceService, useValue: { current: () => workspace, canEdit: () => true } },
    ],
  });
  const harness = await RouterTestingHarness.create('/editor/example');
  const root = harness.routeNativeElement!;
  const button = (title: string) =>
    Array.from(root.querySelectorAll('button')).find((item) => item.textContent?.trim() === title)!;
  const click = (title: string) => {
    button(title).click();
    harness.detectChanges();
  };
  const http = TestBed.inject(HttpTestingController);
  const base = '/api/workspaces/studio/games/example';
  http.expectOne(base).flush({ kind: 'game', title: 'Example' });
  const draft = await vi.waitFor(() => http.expectOne(base + '/draft'));
  draft.flush(
    {
      releaseId: null,
      revision: 'r1',
      content: {
        kit: 'artifact-v1',
        recipe,
        files: [{ path: 'index.html', text: '<h1>Welcome</h1>' }],
      },
    },
    { headers: { 'X-Ayrport-Release-Revision': '1' } }
  );
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(button('Examples'), root.textContent ?? '').toBeDefined();
  });
  return { harness, root, button, click, http, base };
}

it('offers comparison when the ZIP endpoint returns a draft conflict as a Blob', async () => {
  const { harness, button, click, http, base } = await openWorkspace('web-v1');
  click('Build');
  const build = await vi.waitFor(() => http.expectOne(base + '/builds/compile'));
  expect(build.request.responseType).toBe('blob');
  build.flush(new Blob(['{"code":"draft-conflict"}'], { type: 'application/problem+json' }), {
    status: 409,
    statusText: 'Conflict',
  });
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(button('Compare')).toBeDefined();
  });
  expect(button('Test').disabled).toBe(true);
  http.verify();
});

it('names the example before replacing a draft', async () => {
  const { root, click, harness, http } = await openWorkspace();
  click('Examples');
  root.querySelector('button strong')!.closest('button')!.click();
  harness.detectChanges();
  expect(root.querySelector('[role=alertdialog]')?.textContent).toContain('Paper Lighthouse');
  click('Cancel');
  http.verify();
});

async function openPreview() {
  const page = await openWorkspace();
  const { button, click, http, base, harness, root } = page;
  click('Test');
  const build = await vi.waitFor(() => http.expectOne(base + '/builds'));
  const id = '12345678-1234-1234-1234-567890abcdef';
  build.flush({
    id,
    embedUrl:
      'https://t-' + id.replaceAll('-', '') + '.games.example/__launch#ticket=' + 'e'.repeat(64),
    expiresAt: new Date(Date.now() + 120000).toISOString(),
  });
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(button('Save version'), root.textContent ?? '').toBeDefined();
  });
  return { ...page, id };
}

it('requires a fresh playback check before saving', async () => {
  const { button, click, http, base, id, harness, root } = await openPreview();
  click('Save version');
  expect(button('Confirm and save').disabled).toBe(true);
  root.querySelector<HTMLInputElement>('app-dialog input[type=checkbox]')!.click();
  harness.detectChanges();
  expect(button('Confirm and save').disabled).toBe(false);
  click('Cancel');
  click('Save version');
  expect(button('Confirm and save').disabled).toBe(true);
  click('Cancel');
  click('Stop');
  http.expectOne(base + '/builds/' + id).flush(null);
  http.verify();
});

it('prompts another test, without a draft conflict, when the preview was never served or has expired', async () => {
  const { button, click, http, base, id, harness, root } = await openPreview();
  click('Save version');
  root.querySelector<HTMLInputElement>('app-dialog input[type=checkbox]')!.click();
  harness.detectChanges();
  click('Confirm and save');
  // Closing the page now would lose the version.
  const unsaved = () => TestBed.inject(UnsavedChanges).any();
  expect(unsaved()).toBe(true);
  http
    .expectOne(base + '/uploads')
    .flush({ code: 'test-expired' }, { status: 409, statusText: 'Conflict' });
  const stopped = await vi.waitFor(() => http.expectOne(base + '/builds/' + id));
  stopped.flush(null);
  harness.detectChanges();
  expect(root.textContent).toContain('Run Test again');
  expect(button('Compare')).toBeUndefined();
  expect(button('Test').disabled).toBe(false);
  expect(button('Save version')).toBeUndefined();
  expect(unsaved()).toBe(false);
  http.verify();
});

it('says that a draft is not saved, also after something else went wrong', async () => {
  const { click, http, base, harness, root } = await openWorkspace();
  click('Test');
  const build = await vi.waitFor(() => http.expectOne(base + '/builds'));
  build.flush({ detail: 'No place for a test' }, { status: 422, statusText: 'Refused' });
  const alert = () => root.querySelector('p[role=alert]')?.textContent;
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(alert()).toContain('No place for a test');
  });
  (harness.routeDebugElement!.componentInstance as ArtifactWorkspacePage)['draft'].problem.set(
    'Not saved'
  );
  harness.detectChanges();
  expect(alert()).toContain('Not saved');
});
