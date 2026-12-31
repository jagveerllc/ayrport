import type { Ask, AskPrice } from './asks';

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
