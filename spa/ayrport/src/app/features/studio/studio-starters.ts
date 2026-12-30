import type { PublicationKind } from '@/api/types';
import {
  END,
  FOLLOWING,
  type Choice,
  type EditedScene,
  type EditedStory,
} from '../story-editor/story';

/** A revision is a complete, text-only copy. A stored draft never needs this catalog again. */
interface Revision {
  id: string;
  revision: number;
  enabled: boolean;
  title: string;
  summary: string;
  source: string;
  credit: string;
  license: 'Apache-2.0';
  assets: readonly [];
}

export type Starter = Revision &
  ({ kind: 'story'; scenes: EditedScene[] } | { kind: 'poem'; text: string });

function scene(
  id: string,
  title: string,
  text: string,
  next = END,
  choices: Choice[] = []
): EditedScene {
  return { id, title, text, next, choices, durationSeconds: 9, description: '', captions: '' };
}

const rights = {
  credit: '© 2026 The Ayrport Authors',
  license: 'Apache-2.0',
  assets: [],
} as const;

// Only the starter texts are licensed under Apache-2.0. See examples/LICENSE and sdk/LICENSE.
// Story adaptations omit the SDK's media, motion and reader-only parts. See sdk/LICENSE and sdk/NOTICE.
export const STARTERS: readonly Starter[] = [
  {
    ...rights,
    kind: 'story',
    id: 'the-sounding-line',
    revision: 1,
    enabled: true,
    title: 'The Sounding Line',
    source: 'sdk/stories/templates/interactive-fiction/story.json',
    summary: '6 scenes · 2 decisions · 2 endings',
    scenes: [
      scene(
        'ring',
        'A call from below',
        'The cable to the flooded city was cut in May. Tonight the telephone rings.',
        END,
        [
          { id: 'speak', label: 'Give your name', next: 'echo' },
          { id: 'listen', label: 'Listen in silence', next: 'music' },
        ]
      ),
      scene(
        'echo',
        'The answer',
        'A child repeats my name as if learning it for school.',
        'choice'
      ),
      scene(
        'music',
        'A tune',
        'Someone hums the song my father sang when he was afraid.',
        FOLLOWING
      ),
      scene('choice', 'The line', 'A voice asks for the way out.', END, [
        { id: 'guide', label: 'Describe the road', next: 'lights' },
        { id: 'stay', label: 'Stay on the line', next: 'dawn' },
      ]),
      scene('lights', 'Lanterns', 'One by one the streetlights rise to the surface.'),
      scene('dawn', 'Company', 'We run out of words at dawn. Neither of us hangs up.'),
    ],
  },
  {
    ...rights,
    kind: 'story',
    id: 'last-collection',
    revision: 1,
    enabled: true,
    title: 'Last Collection',
    source: 'sdk/stories/templates/illustrated-story/story.json',
    summary: '2 scenes · A linear story',
    scenes: [
      scene(
        'platform',
        'The platform',
        'The train was late again. This time, someone had left a letter.\n\nThe stamp carried tomorrow’s date.',
        FOLLOWING
      ),
      scene(
        'letter',
        'The letter',
        'Inside, the paper smelled of coal smoke.\n\n“Take the long way home,” I’d written.'
      ),
    ],
  },
  {
    ...rights,
    kind: 'poem',
    id: 'paper-boats',
    revision: 1,
    enabled: true,
    title: 'Paper Boats',
    source: 'examples/poems/paper-boats.txt',
    summary: 'Free verse · 2 stanzas',
    text: `We fold the grocery list into a fleet.
On the prow of the smallest boat
your careful hand has written
    pears.

All the way down the gutter
you run beside it, calling out
the names of ports
we haven’t built yet.`,
  },
];

export function examples(kind: PublicationKind, search = '', catalog = STARTERS): Starter[] {
  const term = search.trim().toLowerCase();
  return catalog.filter(
    (item) =>
      item.enabled &&
      item.kind === kind &&
      [
        item.title,
        item.summary,
        item.kind === 'poem' ? item.text : item.scenes.map((s) => s.text).join(' '),
      ].some((text) => text.toLowerCase().includes(term))
  );
}

export function poemDraft(text: string) {
  return { edition: { text }, pictures: {} };
}

export function starterDraft(starter: Starter, title: string) {
  if (starter.kind === 'poem') return poemDraft(starter.text);
  const story: EditedStory = {
    formatVersion: 1,
    id: starter.id,
    title: title.slice(0, 100),
    language: 'en',
    scenes: structuredClone(starter.scenes),
    excerpts: [],
  };
  return { story, files: {} };
}
