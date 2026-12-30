import { HttpTestingController } from '@angular/common/http/testing';
import { Injector, runInInjectionContext, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import {
  StubAuthProvider,
  provideStubAuth,
  provideTestApi,
  provideTestConfig,
} from '@jagveerllc/platform/testing';
import { describe, it, expect, vi } from 'vitest';
import { DraftAutosave } from './draft-autosave';
import { StudioWriting } from './studio-writing';
import { END, newScene, problems, revisedScene, write } from '../story-editor/story';
import {
  originalRange,
  outline,
  poemIssue,
  proposedPoem,
  reviewIssue,
  undoWriting,
  withScene,
  type Poem,
  type StoryTarget,
  type WritingEditor,
} from './writing';

describe('Reviewing writing', () => {
  const poem: Poem = { kind: 'poem', text: '  أولاً\r\n\r\n  🌒 نور\n\n  آخر  ', excerpt: 'نور' };
  it('normalizes only offsets, preserving the surrounding RTL text and warning about a lost excerpt', () => {
    const field = document.createElement('textarea');
    field.value = poem.text;
    field.setSelectionRange(field.value.indexOf('نور'), field.value.indexOf('نور') + 3);
    const range = originalRange(poem.text, field);
    const after = proposedPoem(poem, 'rewrite', range, 'قمر');
    expect(after.text).toBe(poem.text.replace('نور', 'قمر'));
    expect(poemIssue(after.text, after.excerpt)).toContain('exactly');
    expect(poemIssue('א'.repeat(32768), '')).toBe('');
    expect(poemIssue('א'.repeat(32769), '')).toContain('64 KiB');
    expect(undoWriting({ ...after, text: after.text + '!' }, poem, after, range)).toEqual({
      ...poem,
      text: poem.text + '!',
    });
    expect(
      undoWriting({ ...after, text: after.text.replace('قمر', 'ليلة') }, poem, after, range)
    ).toBeNull();
  });

  it('allows a narrated rewrite in the draft while keeping timing review mandatory for versions', () => {
    const scene = {
      ...newScene(END),
      title: 'Overlook',
      text: 'We reached the summit.',
      paragraphIds: ['summit'],
      paragraphCueSeconds: [0],
      durationSeconds: 5,
      audio: 'audio/summit.mp3',
      narration: {
        takes: [
          {
            paragraph: 'summit',
            transcript: 'We reached the summit.',
            name: 'Summit',
            credit: 'Own recording',
            consentAt: '2026-01-01',
            path: 'takes/summit.bin',
          },
        ],
        mixedSeconds: 4,
      },
    };
    const target: StoryTarget = {
      kind: 'story',
      story: {
        formatVersion: 1,
        id: 'trip',
        title: 'Trip',
        language: 'en',
        scenes: [scene],
        excerpts: [],
      },
      scene,
      files: new Set([scene.audio, scene.narration.takes[0].path]),
    };
    const rewrite = (text: string) => withScene(target, revisedScene(scene, text));
    const next = rewrite('At last, the summit.');
    expect(reviewIssue(next)).toBe('');
    expect(next.scene.narration).toBe(scene.narration);
    expect(next.scene.paragraphIds).toEqual(['summit']);
    expect(problems(next.story, next.files)).toMatchObject([
      { scene: scene.id, requiresParagraphReview: true },
    ]);
    expect(reviewIssue(rewrite('At last!\n\nThe summit.'))).toContain('no longer match');
    expect(reviewIssue({ ...next, files: new Set() })).toContain('reviewed mix');
    expect(undoWriting(next, target, next, { start: 0, end: scene.text.length })).toEqual(target);
  });

  it('preserves a locked ending and its cues, allocating new IDs and rejecting cycles', () => {
    const scene = {
      ...newScene(END),
      title: 'One',
      text: 'Keep',
      paragraphIds: ['bookmark'],
      paragraphCueSeconds: [0],
    };
    const target: StoryTarget = {
      kind: 'story',
      story: {
        formatVersion: 1,
        id: 's',
        title: 'Story',
        language: 'en',
        scenes: [scene],
        excerpts: [],
      },
      scene,
      files: new Set(),
    };
    const part = (id: string) => ({
      id,
      title: id,
      description: id,
      durationSeconds: 8,
      text: [id],
    });
    const plan = [
      {
        ...part('start'),
        choices: [
          { id: 'x', label: 'X', next: 'a' },
          { id: 'y', label: 'Y', next: 'b' },
        ],
      },
      part('a'),
      part('b'),
    ];
    const next = outline(target, plan, true);
    expect(problems(next.story, new Set())).toEqual([]);
    const [head, a, b] = write(next.story).scenes;
    expect(head).toMatchObject({
      id: scene.id,
      paragraphIds: ['bookmark'],
      paragraphCueSeconds: [0],
      text: ['Keep'],
    });
    expect(head.choices?.map((choice) => choice.next)).toEqual([a.id, b.id]);
    expect(a.id).not.toBe('a');
    next.story.scenes[1].next = head.id;
    expect(problems(next.story, new Set()).some((issue) => issue.text.includes('forward'))).toBe(
      true
    );
    expect(revisedScene(scene, 'New\n\nKeep').paragraphIds?.[1]).toBe('bookmark');
  });

  it('sends only approved scope, cancels, ignores stale replies, and saves before applying or undoing', async () => {
    const base = '/api/workspaces/w/games/g';
    const path = base + '/draft';
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideTestApi(),
        provideTestConfig(),
        provideStubAuth(new StubAuthProvider().signIn()),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const current = signal<Poem>({ kind: 'poem', text: 'private line\nline two', excerpt: '' });
    const read = () => ({
      content: { edition: { text: current().text, excerpt: null, direction: 'rtl' } },
      releaseId: null,
    });
    const draft = runInInjectionContext(
      TestBed.inject(Injector),
      () =>
        new DraftAutosave(
          () => base,
          read,
          () => {}
        )
    );
    const opening = draft.open();
    http
      .expectOne(path)
      .flush({ ...read(), revision: 'd1' }, { headers: { 'X-Ayrport-Release-Revision': '3' } });
    await opening;
    const editor: WritingEditor = {
      releaseId: () => null,
      base: () => base,
      draft,
      target: current,
      prepare: () => {},
      install: (next) => {
        if (next.kind === 'poem') current.set(next);
      },
    };
    const fixture = TestBed.createComponent(StudioWriting);
    const field = document.createElement('textarea');
    field.value = current().text;
    field.setSelectionRange(13, 21);
    fixture.componentRef.setInput('editor', editor);
    fixture.componentRef.setInput('field', field);
    fixture.detectChanges();
    const ask = path + '/suggestions';
    http.expectOne(ask).flush({
      enabled: true,
      provider: 'Local',
      notice: 'pilot',
      disclosure: 'Private',
      actions: ['rewrite'],
    });
    const button = (name: string) => {
      fixture.detectChanges();
      const el: HTMLElement = fixture.nativeElement;
      return [...el.querySelectorAll('button')].find((b) => b.textContent.trim() === name)!;
    };
    const pending = (url: string) => vi.waitFor(() => http.expectOne(url));
    button('Send request').click();
    const cancelled = await pending(ask);
    expect(cancelled.request.body).toMatchObject({
      revision: 'd1',
      action: 'rewrite',
      start: 13,
      end: 21,
    });
    expect(JSON.stringify(cancelled.request.body)).not.toContain('private');
    button('Cancel request').click();
    expect(cancelled.cancelled).toBe(true);
    button('Send request').click();
    const late = await pending(ask);
    field.setSelectionRange(0, 0);
    late.flush({ ...late.request.body, text: 'New', warnings: [] });
    expect(button('Apply changes')).toBeUndefined();
    field.setSelectionRange(13, 21);
    button('Try again').click();
    const request = await pending(ask);
    request.flush({ ...request.request.body, text: 'New', warnings: [] });
    button('Apply changes').click();
    const save = await pending(path);
    expect(current().text).toContain('line two');
    expect(save.request.headers.get('If-Ayrport-Release-Revision')).toBe('3');
    expect(save.request.body.content.edition).toEqual({
      text: 'private line\nNew',
      excerpt: null,
      direction: 'rtl',
    });
    save.flush({ revision: 'd2' });
    await vi.waitFor(() => expect(current().text).toBe('private line\nNew'));
    button('Undo suggestion').click();
    const undo = await pending(path);
    expect(undo.request.body.revision).toBe('d2');
    undo.flush({ revision: 'd3' });
    await vi.waitFor(() => expect(current().text).toContain('line two'));
    http.verify();
  });
});
