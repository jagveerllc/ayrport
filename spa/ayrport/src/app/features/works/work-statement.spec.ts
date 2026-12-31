import { TestBed } from '@angular/core/testing';
import { WorkStatement } from './work-statement';
import type { WorkFile } from './work-view';

const file: WorkFile = {
  id: 'org.example.moon',
  version: '1.2.0',
  fingerprint: 'f'.repeat(64),
  bytes: 1000,
  source: false,
  language: 'de',
  date: '2026-12-31',
  creators: [{ name: 'Ada <b>Lovelace</b>', role: 'Music', homepage: 'https://ada.example/' }],
  cover: { alt: 'A moon' },
  content: { audience: 'everyone', notes: [] },
  accessibility: { features: ['captions'], hazards: ['flashing'], controls: ['unknown'] },
};

function render(given: Partial<WorkFile> = {}) {
  const fixture = TestBed.createComponent(WorkStatement);
  fixture.componentRef.setInput('file', { ...file, ...given });
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    element,
    /** What it says under a name, or null without one. */
    said: (name: string) => {
      const term = [...element.querySelectorAll('dt')].find((one) => one.textContent === name);
      return term?.nextElementSibling?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
    },
  };
}

describe('WorkStatement', () => {
  it('says that all of it is the maker’s own word, as plain text', () => {
    const { element, said } = render();
    expect(element.textContent).toContain('nobody has checked it');
    expect(said('Made by')).toBe('Ada <b>Lovelace</b> · Music');
    expect(element.querySelector('dl b')).toBeNull();
    expect(said('Language')).toBe('German');
    expect(said('For')).toBe('Everyone');
    expect(said('Risks')).toBe('It flashes');
    expect(said('Version')).toBe('1.2.0 · December 31, 2026');
    expect(said('Accessibility')).toBe('Captions');
    for (const name of ['Copyright', 'Used with', 'Sound', 'Needs', 'Made from', 'Website'])
      expect(said(name), name).toBeNull();
  });

  it('never makes up what the maker left open', () => {
    const { said } = render({
      content: { audience: 'unknown', notes: [] },
      accessibility: { features: ['unknown'], hazards: ['unknown'], controls: ['unknown'] },
    });
    expect(said('For')).toBe('Not stated');
    expect(said('Risks')).toBe('Not stated');
    expect(said('Accessibility')).toBe('Not stated');
    expect(said('License')).toContain('Not stated');
  });

  it('shows the license with its words, and what the work is made from', () => {
    const { element, said } = render({
      license: { spdx: 'CC-BY-4.0', name: 'Attribution', text: '/api/works/w-1/license' },
      basedOn: [{ title: 'Old moon', creators: [{ name: 'Grace' }], license: { spdx: 'CC0-1.0' } }],
      requires: ['webgl2'],
      display: { inputs: ['keyboard', 'touch'], sound: 'optional' },
    });
    expect(said('License')).toMatch(/^Attribution, CC-BY-4.0 ?Read it$/);
    expect(element.querySelector('[data-testid="work-license"] a')!.getAttribute('href')).toBe(
      '/api/works/w-1/license'
    );
    expect(said('Made from')).toMatch(/^Old moon ?Grace ?License: CC0-1.0$/);
    expect(said('Needs')).toBe('3D graphics (WebGL 2)');
    expect(said('Used with')).toBe('Keyboard, Touch');
  });

  it('says which files AI made, and whose single ones are', () => {
    const { element, said } = render({
      files: {
        byAi: { sound: 1, picture: 5 },
        partlyByAi: { game: 1, code: 9 },
        credits: [
          {
            files: { picture: 2 },
            creators: [{ name: 'Ed <i>' }],
            license: { spdx: 'CC-BY-4.0' },
            origins: ['https://ed.example/a', 'javascript:alert(1)'],
          },
          { files: { code: 1, font: 2 }, copyright: '© The font people' },
        ],
        more: 3,
      },
    });
    expect(said('Made with AI')).toBe('5 pictures, 1 sound');
    expect(said('Partly made with AI')).toBe('The game itself, 9 code files');
    expect(said('Single files')).toMatch(
      /^2 pictures ?Ed <i> ?License: CC-BY-4.0 ?Where this is from ?https:\/\/ed.example\/a ?1 code file, 2 typefaces ?© The font people ?And 3 more in the file.$/
    );
    expect(element.querySelectorAll('details a')).toHaveLength(1);
    for (const name of ['Made with AI', 'Partly made with AI', 'Single files'])
      expect(render().said(name), name).toBeNull();
  });

  it('leads only to addresses of the web, and hands them no credit', () => {
    const { element } = render({
      homepage: 'https://moon.example/a',
      creators: [
        { name: 'Ada', homepage: 'https://ada.example/' },
        { name: 'Eve', homepage: 'javascript:alert(1)' },
        { name: 'Bob', homepage: 'nonsense' },
      ],
    });
    const links = [...element.querySelectorAll('a')];
    expect(links.map(({ href }) => href)).toEqual([
      'https://ada.example/',
      'https://moon.example/a',
    ]);
    for (const link of links) expect(link.rel).toBe('noopener noreferrer nofollow');
  });
});
