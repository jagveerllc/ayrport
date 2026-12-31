import { findingOf } from './findings';
import type { Problem } from './packing';

const problem = (message: string, more: Partial<Problem> = {}): Problem =>
  ({ level: 'error', message, entry: 'ayr.json', ...more }) as Problem;

describe('What the packer found', () => {
  it('leads to the form where it is put right, in the form’s words', () => {
    expect(findingOf(problem('"description" is missing.'))).toMatchObject({
      text: 'What it is about is missing.',
      section: 'listing',
      file: null,
    });
    expect(findingOf(problem('"creators[1].name" is missing.')).section).toBe('credits');
    expect(findingOf(problem('"license" has two members.'))).toMatchObject({
      text: '"license" has two members.',
      section: 'credits',
    });
    expect(findingOf(problem('"content.audience" has another word.')).section).toBe('before');
    expect(findingOf(problem('No features.', { rule: 'ACC-3' })).section).toBe('before');
    expect(findingOf(problem('No words.', { rule: 'ACC-4', entry: 'a.png' }))).toMatchObject({
      section: 'pictures',
      file: 'a.png',
    });
  });

  it('leads to the file for everything else', () => {
    expect(
      findingOf(problem('It names a file that isn’t there.', { entry: 'a.html' }))
    ).toMatchObject({ section: 'make', file: 'a.html' });
    expect(findingOf(problem('It is no JSON.')).file).toBe('ayr.json');
  });
});
