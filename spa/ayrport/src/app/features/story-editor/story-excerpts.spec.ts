import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { approveExcerpt, edit, problems, write } from './story';
import { StoryExcerptsForm } from './story-excerpts';
import { openExample, STORY_TOOLS } from './story-package';
import { readFileSync } from 'node:fs';

describe('free excerpts of a paid story', () => {
  it('shows what is included and requires fresh approval when the media changes', () => {
    const tools = new Uint8Array(readFileSync(`public/${STORY_TOOLS}`));
    const example = openExample(tools, 'illustrated-story')!;
    const draft = edit(example.story);
    const files = example.files;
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
      componentRef.setInput('story', { ...draft });
      componentRef.setInput('files', files);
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

  it('requires fresh approval on import, draft reload, edited public copy and same-path media replacement', () => {
    const tools = new Uint8Array(readFileSync(`public/${STORY_TOOLS}`));
    const example = openExample(tools, 'illustrated-story')!;
    const draft = edit(example.story);
    const files = new Map(example.files);
    const ids = example.story.excerpts![0].scenes;
    const needsApproval = () =>
      problems(draft, files, true).some((issue) => issue.text.includes('approve'));
    expect(needsApproval()).toBe(true);
    draft.excerpts[0] = approveExcerpt(draft.excerpts[0], ids, draft, files);
    expect(needsApproval()).toBe(false);
    expect(problems(edit(write(draft)), files, true)).toHaveLength(1);
    expect(problems(JSON.parse(JSON.stringify(draft)), files, true)).toHaveLength(1);
    const scene = draft.scenes.find((scene) => scene.id === ids[0])!;
    const original = { ...scene };
    for (const change of [
      { text: 'A new ending' },
      { captions: 'A new sound' },
      { description: 'A new detail' },
      { interaction: { label: 'Open', reveal: 'Secret', atSeconds: 0 } },
      { hotspots: [{ id: 'spot', label: 'Key', text: 'Behind the door' }] },
    ]) {
      draft.scenes[draft.scenes.findIndex((item) => item.id === scene.id)] = {
        ...original,
        ...change,
      };
      expect(needsApproval()).toBe(true);
    }
    draft.scenes[draft.scenes.findIndex((item) => item.id === scene.id)] = original;
    expect(needsApproval()).toBe(false);
    files.set(original.image!, new Blob(['different file']));
    expect(needsApproval()).toBe(true);
  });
});
