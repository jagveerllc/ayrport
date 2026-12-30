import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { ArtEditor } from './art-editor';
import { blank } from './art-project';

function render(dirty = true) {
  const fixture = TestBed.createComponent(ArtEditor);
  fixture.componentRef.setInput('dirty', dirty);
  const editor = fixture.componentInstance;
  const replaced = vi.fn();
  editor.replaced.subscribe(replaced);
  fixture.detectChanges();
  const root: HTMLElement = fixture.nativeElement;
  const click = (name: string) => {
    const button = Array.from(root.querySelectorAll('button')).find(
      (b) => b.textContent.trim() === name
    );
    button!.click();
    fixture.detectChanges();
  };
  const template = (value: string) => {
    const select = root.querySelector<HTMLSelectElement>(
      'select[aria-label="Start a new project"]'
    )!;
    select.value = value;
    select.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(select.value).toBe('');
  };
  const text = vi.fn(async () => JSON.stringify({ ...blank(), name: 'Saved' }));
  const open = () => {
    const input = root.querySelector<HTMLInputElement>('input[accept*="json"]')!;
    const file = { name: 'Saved.json', size: 100, text };
    Object.defineProperty(input, 'files', { configurable: true, value: [file] });
    input.dispatchEvent(new Event('change'));
    fixture.detectChanges();
  };
  return { editor, replaced, root, click, template, open, text };
}

describe('Replacing artwork', () => {
  it.each([
    ['blank', 'Blank canvas', 'Untitled'],
    ['tide', 'Afterglow', 'Afterglow'],
    ['orbit', 'Transit', 'Transit'],
    ['file', 'Saved.json', 'Saved'],
  ])('requires confirmation before replacing unsaved work with %s', async (action, label, name) => {
    const { editor, replaced, root, click, template, open, text } = render();
    const choose = action === 'file' ? open : () => template(action);
    editor.s.set({ name: 'Unsaved' });
    editor.s.add('text');
    editor.s.undo();
    const edited = editor.s.doc();
    choose();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain(label);
    click('Cancel');
    expect(text).not.toHaveBeenCalled();
    expect(replaced).not.toHaveBeenCalled();
    expect(editor.s.doc()).toBe(edited);
    expect(editor.s.canUndo()).toBe(true);
    expect(editor.s.canRedo()).toBe(true);
    choose();
    click('Replace project');
    await vi.waitFor(() => expect(replaced).toHaveBeenCalledTimes(1));
    expect(editor.sourceName()).toBe(name);
    expect(editor.s.canUndo()).toBe(false);
    expect(editor.s.canRedo()).toBe(false);
  });

  it('keeps history and the current project when a confirmed file is invalid', async () => {
    const { editor, replaced, click, open, text } = render();
    editor.s.add('text');
    editor.s.add('ellipse');
    editor.s.undo();
    const edited = editor.s.doc();
    text.mockResolvedValueOnce('{}');
    open();
    click('Replace project');
    await vi.waitFor(() => expect(editor.s.error()).toBeTruthy());
    expect(editor.s.doc()).toBe(edited);
    expect(editor.s.canUndo()).toBe(true);
    expect(editor.s.canRedo()).toBe(true);
    expect(replaced).not.toHaveBeenCalled();
  });

  it('invalidates pending confirmations and late file reads after further edits', async () => {
    const { editor, replaced, template, open, click, text } = render();
    template('blank');
    editor.s.add('ellipse');
    await editor.confirmReplacement();
    open();
    editor.s.undo();
    await editor.confirmReplacement();
    expect(text).not.toHaveBeenCalled();
    open();
    click('Replace project');
    editor.s.set({ name: 'Newer' });
    await vi.waitFor(() => expect(editor.busy()).toBe(false));
    expect(editor.sourceName()).toBe('Newer');
    expect(editor.s.error()).toContain('artwork changed');
    expect(replaced).not.toHaveBeenCalled();
  });

  it('protects unfinished pen points on clean projects and checks again after each edit', async () => {
    const { editor, replaced, template, open, click, text } = render(false);
    click('Pen');
    const first = { x: 8, y: 12 };
    editor.s.addPoint(first);
    template('blank');
    click('Cancel');
    expect(editor.s.path()).toEqual([first]);
    open();
    expect(editor.pendingProject()?.name).toBe('Saved.json');
    editor.s.addPoint({ x: 20, y: 8 });
    await editor.confirmReplacement();
    expect(text).not.toHaveBeenCalled();
    template('orbit');
    click('Back');
    expect(editor.pendingProject()).toBeNull();
    expect(editor.s.path()).toEqual([first]);
    open();
    click('Replace project');
    editor.s.addPoint({ x: 24, y: 10 });
    await vi.waitFor(() => expect(editor.busy()).toBe(false));
    expect(editor.s.error()).toContain('artwork changed');
    expect(editor.s.path()).toHaveLength(2);
    expect(replaced).not.toHaveBeenCalled();
  });

  it('starts a template or opens a file directly when clean', async () => {
    const { editor, replaced, template, open } = render(false);
    template('orbit');
    await vi.waitFor(() => expect(editor.busy()).toBe(false));
    expect(editor.sourceName()).toBe('Transit');
    open();
    await vi.waitFor(() => expect(replaced).toHaveBeenCalledTimes(2));
    expect(editor.sourceName()).toBe('Saved');
  });
});
