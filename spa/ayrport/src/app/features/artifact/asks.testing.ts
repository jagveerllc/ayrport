import type { Ask, AskPrice } from './asks';
import type { MadeFile } from './made';

/** Two models, of which the second costs three times as much. */
export const testPrices = (about: number): AskPrice[] => [
  { model: 'plain', about, most: about * 4 },
  { model: 'large', about: about * 3, most: about * 12 },
];

/** One that the model works on. */
export const testAsk = (values: Partial<Ask> = {}): Ask => ({
  id: 'a1',
  kind: 'Change',
  state: 'Working',
  step: 'Writing',
  brief: 'Write it as a digit.',
  model: 'plain',
  note: null,
  code: null,
  question: null,
  files: [],
  test: null,
  outcome: null,
  createdAt: '2026-12-31T10:00:00Z',
  endedAt: null,
  ...values,
});

/** One whose change is there. */
export const readyAsk = (values: Partial<Ask> = {}) =>
  testAsk({
    state: 'Ready',
    step: null,
    note: 'It is a digit now.',
    files: [{ path: 'main.js', added: 1, removed: 1 }],
    ...values,
  });

export const testMade = (values: Partial<MadeFile> = {}): MadeFile => ({
  sha256: 'a'.repeat(64),
  type: 'image/jpeg',
  bytes: 900,
  name: 'sleeping-fox.jpg',
  description: 'A fox asleep under a lamp.',
  style: null,
  before: null,
  ...values,
});

/** A picture that waits to be looked at. */
export const drawnAsk = (values: Partial<Ask> = {}) =>
  testAsk({
    kind: 'Picture',
    state: 'Ready',
    step: null,
    brief: 'A fox asleep.',
    note: '',
    picture: { shape: 'wide', clear: false, like: [], change: null, styles: false },
    made: [testMade()],
    ...values,
  });
