import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { edit, problems, write } from './story';
import { StoryExcerptsForm } from './story-excerpts';
import { openExample, STORY_TOOLS } from './story-package';
import { readFileSync } from 'node:fs';

describe('free excerpts of a paid story', () => {
  it('shows what is included and requires fresh approval when the media changes', () => {
    const tools = new Uint8Array(readFileSync(`public/${STORY_TOOLS}`));
    const example = openExample(tools, 'illustrated-story')!;
    const draft = edit(example.story);
    const files = new Set(example.files.keys());
    draft.excerpts[0].approved = undefined;
    const fixture = TestBed.createComponent(StoryExcerptsForm);
    const { componentRef } = fixture;
    componentRef.setInput(
      'places',
      draft.scenes.map(({ id, title }) => ({ id, name: title }))
    );
    componentRef.setInput('paid', true);
    fixture.componentInstance.changed.subscribe((excerpts) => (draft.excerpts = excerpts));
    const render = () => {
      componentRef.setInput('excerpts', draft.excerpts);
      componentRef.setInput('scenes', draft.scenes);
      componentRef.setInput('paths', write(draft).excerpts);
      fixture.detectChanges();
    };
    render();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('ol')?.textContent).toContain('art/bench.svg');
    expect(root.querySelector('ol')?.textContent).not.toContain('art/letter.svg');
    expect(problems(draft, files, true)).toHaveLength(1);
    expect(problems(draft, files)).toEqual([]);
    root.querySelector<HTMLButtonElement>('button.btn-secondary')!.click();
    render();
    expect(problems(draft, files, true)).toEqual([]);
    expect(root.querySelector('[role=status]')?.textContent).toContain('Approved');
    expect(write(draft)).toEqual(example.story);

    draft.scenes = draft.scenes.map((scene, i) =>
      i ? scene : { ...scene, image: 'art/letter.svg' }
    );
    render();
    expect(root.querySelector('ol')?.textContent).toContain('art/letter.svg');
    expect(root.querySelector('[role=status]')).toBeNull();
    expect(problems(draft, files, true)).toHaveLength(1);
  });
});
