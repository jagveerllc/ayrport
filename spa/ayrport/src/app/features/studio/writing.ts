import {
  END,
  newId,
  newScene,
  problems,
  revisedScene,
  type EditedScene,
  type EditedStory,
  type Scene,
} from '../story-editor/story';
import type { Draft, DraftAutosave } from './draft-autosave';

export const tasks = {
  draft: 'Draft a poem',
  rewrite: 'Rewrite the selection',
  breaks: 'Try different line breaks',
  critique: 'Give feedback only',
  excerpt: 'Choose a verbatim excerpt',
  scene: 'Rewrite this scene',
  outline: 'Plan a choice and two endings',
};
export type Action = keyof typeof tasks;
export interface Reply {
  action: Action;
  requestId: string;
  text: string | null;
  scenes: Scene[] | null;
  warnings: string[];
}
export interface Poem {
  kind: 'poem';
  text: string;
  excerpt: string;
}
export interface StoryTarget {
  kind: 'story';
  scene: EditedScene;
  story: EditedStory;
  files: ReadonlySet<string>;
}
export type Target = Poem | StoryTarget;
export interface WritingEditor {
  releaseId: () => string | null;
  base: () => string;
  draft: DraftAutosave;
  target: () => Target;
  prepare: () => void;
  install: (next: Target) => void;
}
export interface Range {
  start: number;
  end: number;
}

export function poemIssue(text: string, excerpt: string): string {
  if (!text.trim()) return 'Write the poem first.';
  if (new TextEncoder().encode(text).length > 65536)
    return 'Shorten the poem to 64 KiB of UTF-8 text.';
  if (excerpt && (!excerpt.trim() || excerpt.length > 1000 || !text.includes(excerpt)))
    return 'The excerpt must match up to 1,000 characters of the poem exactly. Choose another passage or clear it.';
  if (excerpt && excerpt.trim() === text.trim())
    return 'The excerpt is the whole poem. Shorten it, or leave it empty.';
  return '';
}

/** Textareas normalize CR and CRLF. Translate their UTF-16 offsets into the actual stored text. */
export function originalRange(text: string, field: HTMLTextAreaElement): Range {
  const offset = (position: number) => {
    let index = 0;
    for (let i = 0; i < position && index < text.length; i++) {
      if (text[index] === '\r' && text[index + 1] === '\n') index++;
      index++;
    }
    return index;
  };
  return { start: offset(field.selectionStart), end: offset(field.selectionEnd) };
}

export function asDraft(original: Draft, next: Target): Draft {
  const content = original.content;
  if (next.kind === 'story') return { ...original, content: { ...content, story: next.story } };
  const { edition } = content as { edition: object };
  return {
    ...original,
    content: {
      ...content,
      edition: { ...edition, text: next.text || null, excerpt: next.excerpt || null },
    },
  };
}

export function passage(target: Target, action: Action, range: Range): string {
  if (action === 'draft' || action === 'outline') return '';
  if (target.kind === 'story') return target.scene.text;
  return target.text.slice(range.start, range.end);
}

export function proposedPoem(poem: Poem, action: Action, selection: Range, value: string): Poem {
  if (action === 'excerpt') return { ...poem, excerpt: value };
  if (action === 'draft') return { ...poem, text: value };
  const { start, end } = selection;
  return { ...poem, text: poem.text.slice(0, start) + value + poem.text.slice(end) };
}

export function withScene(
  target: StoryTarget,
  scene: EditedScene,
  additions: EditedScene[] = []
): StoryTarget {
  const scenes = target.story.scenes.map((old) => (old.id === scene.id ? scene : old));
  return { ...target, scene, story: { ...target.story, scenes: [...scenes, ...additions] } };
}

/** Only plain copy comes from a plan. New IDs and all links are local. No media or
 * arbitrary provider-supplied keys are copied into a scene. */
export function outline(target: StoryTarget, proposed: Scene[], lock: boolean): StoryTarget {
  const [opening, left, right] = proposed;
  if (
    proposed.length !== 3 ||
    target.scene.next !== END ||
    target.scene.choices.length ||
    opening.choices?.length !== 2 ||
    opening.next ||
    left.choices?.length ||
    right.choices?.length ||
    left.next ||
    right.next ||
    new Set(proposed.map((scene) => scene.id)).size !== 3 ||
    proposed.some(
      (scene) =>
        !Array.isArray(scene.text) ||
        !scene.text.every((line) => typeof line === 'string') ||
        typeof scene.title !== 'string'
    )
  )
    throw new Error('Invalid outline.');
  const choices = opening.choices;
  const endings = [left, right].map((scene) =>
    revisedScene({ ...newScene(END), title: scene.title }, scene.text.join('\n\n'))
  );
  const scene = lock
    ? target.scene
    : revisedScene({ ...target.scene, title: opening.title }, opening.text.join('\n\n'));
  return withScene(
    target,
    {
      ...scene,
      choices: choices.map((choice) => {
        const destination = [left, right].findIndex((end) => end.id === choice.next);
        if (destination < 0 || typeof choice.label !== 'string') throw new Error('Invalid choice.');
        return { id: newId('choice'), label: choice.label, next: endings[destination].id };
      }),
    },
    endings
  );
}

export function reviewIssue(next: Target): string {
  if (next.kind === 'poem') return poemIssue(next.text, next.excerpt);
  // Apply writes a draft. Defer only the edited scene's manual review to the editor.
  const blocking = problems(next.story, next.files).find(
    (issue) => !issue.requiresParagraphReview || issue.scene !== next.scene.id
  );
  return blocking?.text ?? '';
}

/** Reverse only the exact inserted span. Later typing outside it is kept. If the new
 * location isn't unambiguous or an edit touched the span, leave the editor alone. */
export function undoWriting(
  current: Target,
  before: Target,
  after: Target,
  range: Range
): Target | null {
  if (current.kind === 'poem' && before.kind === 'poem' && after.kind === 'poem') {
    let text = current.text;
    if (before.text !== after.text) {
      const inserted = after.text.slice(
        range.start,
        after.text.length - (before.text.length - range.end)
      );
      const offset = current.text === after.text ? range.start : current.text.indexOf(inserted);
      if (!inserted || offset < 0) return null;
      if (current.text !== after.text) {
        const left = after.text.slice(0, range.start);
        const right = after.text.slice(range.start + inserted.length);
        if (
          offset !== current.text.lastIndexOf(inserted) ||
          after.text.indexOf(inserted) !== after.text.lastIndexOf(inserted) ||
          (current.text.slice(0, offset) !== left &&
            current.text.slice(offset + inserted.length) !== right)
        )
          return null;
      }
      text =
        text.slice(0, offset) +
        before.text.slice(range.start, range.end) +
        text.slice(offset + inserted.length);
    }
    if (after.excerpt !== before.excerpt && current.excerpt !== after.excerpt) return null;
    return {
      ...current,
      text,
      excerpt: after.excerpt === before.excerpt ? current.excerpt : before.excerpt,
    };
  }
  if (
    current.kind === 'story' &&
    before.kind === 'story' &&
    after.kind === 'story' &&
    current.scene.id === before.scene.id
  ) {
    const added = after.story.scenes.slice(before.story.scenes.length);
    const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b);
    if (
      !same(current.scene, after.scene) ||
      added.some(
        (scene) =>
          !same(
            current.story.scenes.find((old) => old.id === scene.id),
            scene
          )
      )
    )
      return null;
    const remaining = current.story.scenes.filter(
      (old) => !added.some((scene) => scene.id === old.id)
    );
    const restored = withScene(
      { ...current, story: { ...current.story, scenes: remaining } },
      before.scene
    );
    if (!same(restored.story, before.story) && reviewIssue(restored)) return null;
    return restored;
  }
  return null;
}
