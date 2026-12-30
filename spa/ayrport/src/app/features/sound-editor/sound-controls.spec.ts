import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { SoundEditor } from './sound-editor';

describe('Sound editor controls', () => {
  it('toggles a note, locks its bar, undoes the lock and prepares WAV for the host', async () => {
    const fixture = TestBed.createComponent(SoundEditor);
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
