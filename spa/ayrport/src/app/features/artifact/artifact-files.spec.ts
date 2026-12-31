import { TestBed } from '@angular/core/testing';
import { describe, it, expect } from 'vitest';
import { ArtifactFiles } from './artifact-files';
import type { ArtifactProject } from './project';

function editProject() {
  const fixture = TestBed.createComponent(ArtifactFiles);
  const root = fixture.nativeElement as HTMLElement;
  const project: ArtifactProject = {
    kit: 'artifact-v1',
    recipe: 'static-v1',
    files: [
      { path: 'index.html', text: '<body>Page</body>' },
      { path: 'main.js', text: '// scene' },
    ],
  };
  const edits: ArtifactProject[] = [];
  fixture.componentRef.setInput('project', project);
  fixture.componentRef.setInput('read', async () => new Blob());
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
  return { fixture, root, edits, click, submit };
}
describe('Artifact files', () => {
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
  it('signals active imports and explains interruption before applying changes', async () => {
    const { fixture, root, edits } = editProject();
    const activity: boolean[] = [];
    fixture.componentInstance.importing.subscribe((value) => activity.push(value));
    const picker = root.querySelector<HTMLInputElement>('input[type=file]')!;
    Object.defineProperty(picker, 'files', { value: [new File(['line'], 'story.txt')] });
    picker.dispatchEvent(new Event('change'));
    expect(activity).toEqual([true]);
    fixture.componentRef.setInput('disabled', true);
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
    expect(activity).toEqual([true, false]);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Import cancelled');
    expect(edits).toHaveLength(0);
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
