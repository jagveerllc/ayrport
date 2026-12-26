import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { edit } from './story';
import { StoryDrafts, type StoryDraft } from './story-drafts';

const draft = (title: string, release: string | null = null): StoryDraft => ({
  story: { ...edit({ id: 's', title, scenes: [] } as never) },
  release,
  changed: true,
});

describe('drafts in this browser', () => {
  let factory: IDBFactory;
  beforeEach(() => {
    factory = new IDBFactory();
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
  });
  afterEach(() => vi.unstubAllGlobals());

  it('keeps a story and its files for one person', async () => {
    const mine = new StoryDrafts(factory, 'ann', 'story-1');
    expect(await mine.read()).toBeNull();

    await mine.write(draft('First'));
    await mine.addFile('art/moon.webp', new Blob(['moon']));
    await mine.write(draft('Second'));

    const kept = (await mine.read())!;
    expect(kept.draft.story.title).toBe('Second');
    expect([...kept.files.keys()]).toEqual(['art/moon.webp']);
    expect(await new StoryDrafts(factory, 'bob', 'story-1').read()).toBeNull();
    expect(await new StoryDrafts(factory, 'ann', 'story-2').read()).toBeNull();
  });

  it('starts over with another story, and forgets one', async () => {
    const drafts = new StoryDrafts(factory, 'ann', 'story-1');
    const other = new StoryDrafts(factory, 'ann', 'story-2');
    await other.write(draft('Other'));
    await drafts.replace(draft('First'), new Map([['art/old.png', new Blob(['old'])]]));
    await drafts.replace(draft('Second', 'r-2'), new Map([['art/new.png', new Blob(['new'])]]));

    const kept = (await drafts.read())!;
    expect(kept.draft.release).toBe('r-2');
    expect([...kept.files.keys()]).toEqual(['art/new.png']);
    expect((await other.read())!.draft.story.title).toBe('Other');

    await drafts.delete();
    expect(await drafts.read()).toBeNull();
    expect(await other.read()).not.toBeNull();
  });
});
