import { languageName, textIn } from './listing-text';
import type { WorkFile } from './work-view';

const language = 'en-GB';
const file = {
  language,
  translations: {
    'pt-BR': { title: 'Lua', description: 'Uma lua' },
    de: { title: 'Mond', description: 'Ein Mond' },
  },
} as unknown as WorkFile;
const work = { id: 'w-1', slug: 'moon', title: 'Moon', description: 'A moon', language, file };

describe('textIn', () => {
  it.each([
    [['de-AT', 'en'], 'Mond', 'de'],
    [['pt'], 'Lua', 'pt-BR'],
    [['PT-br'], 'Lua', 'pt-BR'],
    // What the person reads first is what the file was written in.
    [['en-US', 'de'], 'Moon', 'en-GB'],
    [['fr', 'de'], 'Mond', 'de'],
    [['fr'], 'Moon', 'en-GB'],
    [[], 'Moon', 'en-GB'],
  ])('for %j is “%s”', (wanted, title, language) => {
    expect(textIn(work, wanted)).toMatchObject({ title, language });
  });

  it('is as it is without a file', () => {
    expect(textIn({ ...work, language: null, file: undefined }, ['de'])).toEqual({
      title: 'Moon',
      description: 'A moon',
      language: null,
    });
  });
});

describe('languageName', () => {
  it('names a language in that of the page', () => {
    expect(languageName('pt-BR', 'en')).toBe('Brazilian Portuguese');
    expect(languageName('de', 'fr')).toBe('allemand');
    expect(languageName('zxx', 'en')).toBe('No words');
  });

  it('shows a tag that no browser knows as it is', () => {
    expect(languageName('not a tag', 'en')).toBe('not a tag');
  });
});
