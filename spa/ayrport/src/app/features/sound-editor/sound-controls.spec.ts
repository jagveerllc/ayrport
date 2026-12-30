import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { SoundEditor } from './sound-editor';
import { blank } from './sound-project';

function diskProject(name: string) {
  const { originals, ...score } = blank();
  const text = vi.fn(async () => JSON.stringify({ score: { ...score, name }, sources: originals }));
  return { file: { size: 100, name: name + '.json', text } as unknown as File, text };
}

function render(dirty = false) {
  const fixture = TestBed.createComponent(SoundEditor);
  fixture.componentRef.setInput('dirty', dirty);
  const editor = fixture.componentInstance;
  const changed = vi.fn(),
    review = vi.fn(),
    replaced = vi.fn();
  editor.changed.subscribe(changed);
  editor.review.subscribe(review);
  editor.replaced.subscribe(replaced);
  fixture.detectChanges();
  const root: HTMLElement = fixture.nativeElement;
  const click = (name: string) => {
    const button = Array.from(root.querySelectorAll('button')).find(
      (b) => b.textContent.trim() === name
    );
    expect(button).toBeDefined();
    button!.click();
    fixture.detectChanges();
  };
  const choose = (file: File) => {
    const input = root.querySelector<HTMLInputElement>('input[accept*="json"]')!;
    Object.defineProperty(input, 'files', { configurable: true, value: [file] });
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  };
  return { fixture, editor, changed, review, replaced, root, click, choose };
}

describe('Sound editor controls', () => {
  it('waits for confirmation before decoding a local project and preserves history on cancel', async () => {
    const { editor, changed, replaced, root, click, choose } = render(true);
    const { file, text } = diskProject('Replacement');
    editor.s.set({ name: 'Unsaved' });
    choose(file);
    expect(root.textContent).toContain('Replacement.json');
    click('Cancel');
    expect(text).not.toHaveBeenCalled();
    expect(editor.sourceName()).toBe('Unsaved');
    expect(editor.s.canUndo()).toBe(true);
    expect(replaced).not.toHaveBeenCalled();
    choose(file);
    click('Replace project');
    await vi.waitFor(() => expect(replaced).toHaveBeenCalledTimes(1));
    expect(editor.sourceName()).toBe('Replacement');
    expect(changed).toHaveBeenCalledTimes(2);
    expect(editor.pendingProject()).toBeNull();
    expect(editor.s.canUndo()).toBe(false);
    expect(editor.s.canRedo()).toBe(false);
  });

  it('invalidates a pending confirmation on edits and ignores late disk reads after further edits', async () => {
    const { editor, replaced, choose, click } = render(true);
    const { file, text } = diskProject('Stale');
    choose(file);
    editor.s.set({ name: 'Updated' });
    await editor.confirmReplacement();
    expect(text).not.toHaveBeenCalled();
    choose(file);
    click('Replace project');
    editor.s.set({ name: 'Newer' });
    await vi.waitFor(() => expect(editor.busy()).toBe(false));
    expect(editor.sourceName()).toBe('Newer');
    expect(editor.s.error()).toContain('project changed');
    expect(replaced).not.toHaveBeenCalled();
    choose(file);
    await editor.importProject(diskProject('Library').file);
    expect(editor.pendingProject()).toBeNull();
    expect(editor.sourceName()).toBe('Library');
    expect(replaced).not.toHaveBeenCalled();
  });

  it('opens a clean project directly', async () => {
    const { editor, replaced, choose } = render();
    choose(diskProject('Clean').file);
    await vi.waitFor(() => expect(replaced).toHaveBeenCalledTimes(1));
    expect(editor.sourceName()).toBe('Clean');
  });

  it('toggles a note, locks its bar, undoes the lock and prepares WAV for the host', async () => {
    const { fixture, editor, changed, review, replaced, root, click } = render();
    const note = root.querySelector<HTMLButtonElement>('button[aria-label="C4, step 1"]')!;
    expect(note.getAttribute('aria-pressed')).toBe('false');
    note.click();
    fixture.detectChanges();
    expect(note.getAttribute('aria-pressed')).toBe('true');
    expect(editor.selection().notes[0]).toMatchObject({ pitch: 60, step: 0, bar: 1 });
    click('Lock bar 1');
    expect(note.disabled).toBe(true);
    expect(editor.selection().lockedBars).toEqual([1]);
    click('Undo');
    expect(note.disabled).toBe(false);
    expect(changed).toHaveBeenCalledTimes(3);
    expect(replaced).not.toHaveBeenCalled();
    click('Beat kit');
    expect(root.querySelector('button[aria-label="Kick, step 1"]')).toBeTruthy();
    await editor.prepare(true);
    expect(review).toHaveBeenCalledWith({
      file: expect.objectContaining({ type: 'audio/wav' }),
      credit: '',
    });
  });
});
