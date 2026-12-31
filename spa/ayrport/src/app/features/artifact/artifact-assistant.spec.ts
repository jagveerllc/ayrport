import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, it, expect, vi } from 'vitest';
import { provideTestInstance } from '@/core/instance.testing';
import { ArtifactAssistant } from './artifact-assistant';
import { excerpt, review, selection, shareable } from './assistant-scope';
import type { ArtifactProject } from './project';
import type { DraftSnapshot } from '../studio/draft-autosave';

const path = 'main.js';
const source = { path, text: 'secret context\r\nstart 🚀 here' };
const scope = { path, start: 16, end: 24 };
const project: ArtifactProject = {
  kit: 'artifact-v1',
  recipe: 'static-v1',
  files: [
    source,
    { path: 'index.html', text: '<main></main>' },
    { path: 'a.png', sha256: 'a'.repeat(64) },
  ],
};
const snapshot: DraftSnapshot = {
  author: 'private',
  base: '/api/game',
  releaseId: null,
  revision: 'first',
  releaseRevision: '42',
  selection: '',
  fingerprint: source.text,
};
const proposal = {
  summary: '<iframe></iframe>',
  edits: [{ path, text: 'start now' }],
};
const url = '/api/game/draft/assistant';
const settings = { enabled: true, maximumFiles: 4, maximumCharacters: 16000 };
const models = [
  { id: 'plain', name: 'Plain', usageMultiplier: 1, default: true },
  { id: 'large', name: 'Large', usageMultiplier: 3 },
];

describe('Assistant scopes', () => {
  it('maps textarea ranges to original UTF-16 offsets and rejects half a character', () => {
    const editor = document.createElement('textarea');
    editor.value = source.text;
    editor.setSelectionRange(15, 23);
    expect(selection(source, editor)).toEqual(scope);
    expect(excerpt(source, scope)).toBe('start 🚀');
    editor.setSelectionRange(15, 22);
    expect(selection(source, editor)).toBeNull();
    editor.value += ' else';
    expect(selection(source, editor)).toBeNull();
  });
  it('replaces only approved text, preserving untouched source bytes', () => {
    const result = review(project, snapshot, [scope], proposal);
    expect(result.next.files[0]).toEqual({ path, text: 'secret context\r\nstart now here' });
    expect(result.diffs[0]).toMatchObject({ prefix: 'start ', removed: '🚀', added: 'now' });
    expect(result.source.files[0]).toEqual(source);
  });
  it('refuses renamed files, duplicate changes and private files', () => {
    for (const response of [
      { edits: [...proposal.edits, ...proposal.edits] },
      { edits: [{ path: 'other.js', text: 'new' }] },
      { edits: [{ path: 'a.png', text: 'new' }] },
      { edits: [{ path, text: '\0' }] },
    ])
      expect(() =>
        review(project, snapshot, [scope, { path: 'index.html' }], {
          ...proposal,
          ...response,
        })
      ).toThrow();
    for (const name of [
      'credentials.js',
      'dist/test.js',
      '.env',
      'dev.env.local',
      'nested/secret.yaml',
    ])
      expect(shareable({ path: name, text: 'abc' })).toBe(false);
    expect(shareable(project.files[2])).toBe(false);
  });
});

async function setup(enabled = true) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideTestInstance({ aiModels: models }),
    ],
  });
  const fixture = TestBed.createComponent(ArtifactAssistant);
  const http = TestBed.inject(HttpTestingController);
  const root = fixture.nativeElement as HTMLElement;
  const content = signal(project);
  let current = snapshot;
  const apply = vi.fn(async (from: DraftSnapshot, next: ArtifactProject) => {
    if (from !== current) return false;
    current = { ...current, revision: 'second' };
    content.set(next);
    return true;
  });
  const session = {
    base: snapshot.base,
    project: content,
    apply,
    draft: {
      state: signal('saved'),
      conflictAt: vi.fn(),
      isCurrent: (s: DraftSnapshot) => s === current,
      flushAndSnapshot: async () => current,
    },
  };
  fixture.componentRef.setInput('session', session);
  fixture.detectChanges();
  http.expectNone(url);
  fixture.componentInstance.open(scope);
  http.expectOne(url).flush({ ...settings, enabled });
  const tick = async () => {
    await Promise.resolve();
    await Promise.resolve();
    fixture.detectChanges();
  };
  await tick();
  const button = (label: string) =>
    Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.trim() === label)!;
  const prompt = (text: string) => {
    const editor = root.querySelector('textarea')!;
    editor.value = text;
    editor.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  const request = async () => {
    prompt('Update opening');
    button('Request proposal').click();
    await tick();
    return http.expectOne(url);
  };
  return { fixture, http, root, content, apply, button, tick, prompt, request, session };
}

describe('Assistant requests', () => {
  it('stays optional when the server is disabled', async () => {
    const { root, button, http } = await setup(false);
    expect(root.textContent).toContain('The Assistant isn’t available');
    expect(button('Files & code')).toBeDefined();
    expect(root.querySelector('textarea')).toBeNull();
    http.verify();
  });
  it('says who reads the text, and sends only where it is and the chosen model', async () => {
    const { root, button, tick, prompt, request, http } = await setup();
    expect(button('Request proposal').disabled).toBe(true);
    expect(root.textContent).toContain('go to Plain and count as usage.');
    const model = root.querySelector<HTMLSelectElement>('[data-testid="ai-model"]')!;
    model.value = 'large';
    model.dispatchEvent(new Event('change'));
    prompt('Try');
    expect(root.textContent).toContain('go to Large and count as usage.');
    const req = await request();
    expect(req.request.body).toEqual({
      files: [scope],
      revision: 'first',
      releaseRevision: '42',
      brief: 'Update opening',
      model: 'large',
    });
    button('Cancel request').click();
    await tick();
    expect(req.cancelled).toBe(true);
    expect(root.textContent).toContain('it still counts as usage');
    http.verify();
  });
  it('renders inert private changes, applies them only on confirmation, and supports undo', async () => {
    const { request, apply, tick, content, root, button, http } = await setup();
    const req = await request();
    req.flush(proposal);
    await tick();
    expect(apply).not.toHaveBeenCalled();
    expect(root.querySelector('iframe')).toBeNull();
    expect(root.textContent).toContain('start now');
    button('Apply to shared draft').click();
    await tick();
    await tick(); // The undo action waits for the post-save snapshot.
    expect(content().files[0]).toEqual({ path, text: 'secret context\r\nstart now here' });
    button('Undo changes').click();
    await tick();
    expect(content()).toEqual(project);
    expect(apply).toHaveBeenCalledTimes(2);
    http.verify();
  });
  it('shows why there is no proposal in the words of the server', async () => {
    const { request, tick, http, button, root } = await setup();
    const req = await request();
    req.flush(
      { type: 'usage-limit', detail: 'This workspace has used all of its usage.' },
      { status: 402, statusText: 'Payment Required' }
    );
    await tick();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('used all of its usage');
    // What they wrote and chose is still there, for another try.
    expect(root.querySelector('textarea')!.value).toBe('Update opening');
    expect(button('Request proposal').disabled).toBe(false);
    http.verify();
  });
  it('routes server draft conflicts to the existing compare workflow', async () => {
    const { request, tick, http, session, apply } = await setup();
    const req = await request();
    req.flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await tick();
    expect(session.draft.conflictAt).toHaveBeenCalledWith(snapshot);
    expect(apply).not.toHaveBeenCalled();
    http.verify();
  });
  it('can discard a proposal without writing the draft', async () => {
    const { request, tick, http, button, content, apply } = await setup();
    const req = await request();
    req.flush(proposal);
    await tick();
    button('Discard proposal').click();
    await tick();
    expect(apply).not.toHaveBeenCalled();
    expect(content()).toEqual(project);
    http.verify();
  });
  it('discards a late response after the creator edits the project', async () => {
    const { request, apply, tick, content, root, http } = await setup();
    const req = await request();
    content.set({ ...project, files: [{ path, text: 'replacement' }] });
    req.flush(proposal);
    await tick();
    expect(root.textContent).toContain('make a new request');
    expect(apply).not.toHaveBeenCalled();
    http.verify();
  });
});
