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
      provideRouter([{ path: 'editor/:workId', component: ArtifactWorkspacePage }]),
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
  const base = '/api/workspaces/studio/works/example';
  http.expectOne(base).flush({ title: 'Example' });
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
    expect(button('History'), root.textContent ?? '').toBeDefined();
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

async function openPreview() {
  const page = await openWorkspace();
  const { button, click, http, base, harness, root } = page;
  click('Test');
  const build = await vi.waitFor(() => http.expectOne(base + '/builds'));
  const id = '12345678-1234-1234-1234-567890abcdef';
  const origin = 'https://t-' + id.replaceAll('-', '') + '.works.example';
  build.flush({
    launchId: id,
    releaseId: null,
    address: origin + '/__ayr/#' + 'e'.repeat(64),
    origin,
    entry: 'index.html',
    expiresAt: new Date(Date.now() + 120000).toISOString(),
    contents: {},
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

it('asks before the page closes while a version is saved, and says why it was refused', async () => {
  const { button, click, http, base, harness, root } = await openPreview();
  click('Save version');
  root.querySelector<HTMLInputElement>('app-dialog input[type=checkbox]')!.click();
  harness.detectChanges();
  click('Confirm and save');
  const unsaved = () => TestBed.inject(UnsavedChanges).any();
  expect(unsaved()).toBe(true);
  http
    .expectOne(base + '/versions')
    .flush({ detail: 'The cover is missing.' }, { status: 400, statusText: 'Refused' });
  await vi.waitFor(() => {
    harness.detectChanges();
    expect(root.textContent).toContain('The cover is missing.');
  });
  expect(button('Compare')).toBeUndefined();
  expect(button('Restart test').disabled).toBe(false);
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
