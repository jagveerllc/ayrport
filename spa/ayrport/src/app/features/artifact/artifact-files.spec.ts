import { TestBed } from '@angular/core/testing';
import { describe, it, expect } from 'vitest';
import { ArtifactFiles } from './artifact-files';
import { Packer } from './packer';
import * as packing from './packing';
import type { ArtifactProject } from './project';

function editProject() {
  let read: Promise<unknown> = Promise.resolve();
  const packer = {
    run: (_: 'readFiles', files: packing.NamedFile[]) => (read = packing.readFiles(files)),
  };
  TestBed.configureTestingModule({ providers: [{ provide: Packer, useValue: packer }] });
  const fixture = TestBed.createComponent(ArtifactFiles);
  const root = fixture.nativeElement as HTMLElement;
  const project: ArtifactProject = {
    files: [
      { path: 'index.html', text: '<body>Page</body>' },
      { path: 'main.js', text: '// scene' },
    ],
  };
  const edits: ArtifactProject[] = [];
  fixture.componentRef.setInput('project', project);
  fixture.componentRef.setInput('read', async () => new Blob());
  fixture.componentRef.setInput('assistant', true);
  fixture.componentInstance.changed.subscribe(({ project: next }) => {
    edits.push(next);
    fixture.componentRef.setInput('project', next);
  });
  fixture.detectChanges();
  const click = (label: string) => {
    const button = Array.from(root.querySelectorAll('button')).find(
      (b) => b.title === label || b.textContent?.trim() === label
    );
    expect(button).toBeDefined();
    button!.click();
    fixture.detectChanges();
  };
  const submit = (path: string) => {
    root.querySelector<HTMLInputElement>('input[aria-label="File path"]')!.value = path;
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    fixture.detectChanges();
  };
  const add = async (...files: File[]) => {
    const picker = root.querySelector<HTMLInputElement>('input[type=file]')!;
    Object.defineProperty(picker, 'files', { value: files, configurable: true });
    picker.dispatchEvent(new Event('change'));
    return async () => {
      await read;
      await new Promise((resolve) => setTimeout(resolve));
      fixture.detectChanges();
    };
  };
  return { fixture, root, edits, click, submit, add };
}
const getSelectionOf = (field: Element | null) =>
  field instanceof HTMLInputElement
    ? field.value.slice(field.selectionStart ?? 0, field.selectionEnd ?? 0)
    : null;

describe('Artifact files', () => {
  it('leads the keyboard into the field for a name, and back out of it', async () => {
    const { fixture, root, click, submit } = editProject();
    const focused = async () => {
      await fixture.whenStable();
      return (
        document.activeElement!.getAttribute('aria-label') ??
        document.activeElement!.textContent!.trim()
      );
    };
    const escape = () => {
      document.activeElement!.dispatchEvent(
        new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })
      );
      fixture.detectChanges();
    };
    click('New file');
    expect(await focused()).toBe('File path');
    escape();
    expect(root.querySelector('form')).toBeNull();
    expect(await focused()).toBe('New file');
    click('Rename');
    expect(await focused()).toBe('File path');
    // One can type a new name at once.
    expect(getSelectionOf(document.activeElement)).toBe('index.html');
    click('Cancel');
    expect(await focused()).toBe('Rename');
    click('Rename');
    submit('start.html');
    expect(await focused()).toBe('Rename');
    click('New file');
    submit('notes.txt');
    expect(await focused()).toBe('Edit notes.txt');
    // Choosing a file leaves the focus on it.
    click('Rename');
    root.querySelector<HTMLButtonElement>('button.path[title="main.js"]')!.focus();
    click('main.js');
    expect(document.activeElement!.getAttribute('title')).toBe('main.js');
  });
  it('keeps a file intact on a conflicting rename and removes it only after confirmation', () => {
    const { click, root, submit, edits } = editProject();
    click('New file');
    submit('scenes/level.js');
    expect(root.querySelector('textarea')?.getAttribute('aria-label')).toBe('Edit scenes/level.js');
    click('Rename');
    submit('MAIN.js');
    expect(root.querySelector('[role="alert"]')).not.toBeNull();
    expect(edits.length).toBe(1);
    submit('scenes/second.js');
    click('Delete');
    expect(edits.at(-1)?.files[2].path).toBe('scenes/second.js');
    expect(root.querySelector('app-confirm-dialog')?.textContent).toContain('scenes/second.js');
    click('Cancel');
    expect(root.querySelector('app-confirm-dialog')).toBeNull();
    click('Delete');
    click('Delete file');
    expect(edits.at(-1)?.files.map((f) => f.path)).toEqual(['index.html', 'main.js']);
  });
  it('writes into no other file than the one it shows', () => {
    const { root, edits } = editProject();
    const box = root.querySelector('textarea')!;
    // Somebody chose another file and typed, and the page had no time to draw it yet.
    root.querySelector<HTMLButtonElement>('button[title="main.js"]')!.click();
    box.value = '<body>Page</body>x';
    box.dispatchEvent(new Event('input'));
    expect(edits).toHaveLength(0);
    expect(box.value).toBe('// scene');
  });
  it('keeps the ends of the lines', () => {
    const { fixture, root, edits, click } = editProject();
    fixture.componentRef.setInput('project', {
      files: [{ path: 'notes.txt', text: 'one\r\ntwo\r\n' }],
    });
    fixture.detectChanges();
    click('notes.txt');
    const box = root.querySelector('textarea')!;
    box.value = 'one\ntwo\nthree\n';
    box.dispatchEvent(new Event('input'));
    expect(edits.at(-1)?.files[0]).toEqual({
      path: 'notes.txt',
      text: 'one\r\ntwo\r\nthree\r\n',
    });
  });
  it('signals active imports and explains interruption before applying changes', async () => {
    const { fixture, root, edits, add } = editProject();
    const activity: boolean[] = [];
    fixture.componentInstance.importing.subscribe((value) => activity.push(value));
    const done = await add(new File(['line'], 'story.txt'));
    expect(activity).toEqual([true]);
    fixture.componentRef.setInput('disabled', true);
    fixture.detectChanges();
    await done();
    expect(activity).toEqual([true, false]);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Add yours again');
    expect(edits).toHaveLength(0);
  });
  it('puts a file that somebody adds in the place of one with the same name', async () => {
    const { root, edits, add } = editProject();
    const done = await add(
      new File(['new'], 'main.js'),
      new File([new Uint8Array([137, 80, 0])], 'sea.png')
    );
    await done();
    expect(edits.at(-1)?.files).toEqual([
      { path: 'index.html', text: '<body>Page</body>' },
      { path: 'main.js', text: 'new' },
      { path: 'sea.png', sha256: expect.stringMatching(/^[0-9a-f]{64}$/) },
    ]);
    expect(root.querySelector('[role="status"]')?.textContent).toContain('One file was replaced');
  });
  it('offers the visible selection for review without sending the file contents', () => {
    const { fixture, root, click } = editProject();
    const choices: unknown[] = [];
    fixture.componentInstance.ask.subscribe((scope) => choices.push(scope));
    const box = root.querySelector('textarea')!;
    box.setSelectionRange(6, 10);
    click('Ask the Assistant');
    expect(choices).toEqual([{ path: 'index.html', start: 6, end: 10 }]);
    box.setSelectionRange(0, 0);
    click('Ask the Assistant');
    expect(choices.at(-1)).toEqual({ path: 'index.html' });
  });
  it('searches and edits source as plain text', () => {
    const { fixture, click, root, edits } = editProject();
    const search = root.querySelector<HTMLInputElement>('input[type=search]')!;
    search.value = 'Main';
    search.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(root.querySelectorAll('.paths button')).toHaveLength(1);
    click('main.js');
    const code = root.querySelector('textarea')!;
    expect(code.value).toBe('// scene');
    code.value = '<iframe src="https://example.invalid"></iframe>';
    code.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    expect(root.querySelector('iframe')).toBeNull();
    expect(edits.at(-1)?.files[1]).toEqual({ path: 'main.js', text: code.value });
    fixture.componentRef.setInput('disabled', true);
    fixture.detectChanges();
    expect(code.readOnly).toBe(true);
  });
});
