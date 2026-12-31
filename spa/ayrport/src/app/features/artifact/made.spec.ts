import { testMade as made } from './asks.testing';
import { type List, parseList } from './contents';
import {
  BY_AI,
  PARTLY_BY_AI,
  inWork,
  namedIn,
  placeOf,
  replaces,
  withMade,
  withoutMade,
} from './made';
import { type ArtifactFile, type ArtifactProject, aboutFile, textOf } from './project';

const [first, second, own] = ['1', '2', '3'].map((one) => one.repeat(64));
const work = (list: List = {}, ...files: ArtifactFile[]): ArtifactProject => ({
  files: [
    { path: 'ayr.json', text: JSON.stringify({ title: 'Snow', ...list }, null, 2) + '\n' },
    { path: 'index.html', text: '<p>Snow</p>' },
    ...files,
  ],
});
const listOf = (project: ArtifactProject) => parseList(textOf(project, 'ayr.json')!)!;
const said = aboutFile;
const fox = made({ sha256: first });
const voice = made({
  sha256: second,
  type: 'audio/mpeg',
  name: 'lamp.mp3',
  description: null,
});

describe('What the AI model made, in the work', () => {
  it('goes in under a name that is free, and the work says that AI made it', () => {
    const before = work();
    const { project, path, was } = withMade(before, fox);
    expect([path, was]).toEqual(['pictures/sleeping-fox.jpg', null]);
    expect(placeOf(project, first)).toBe(path);
    expect(said(project, path)).toEqual({
      path,
      description: 'A fox asleep under a lamp.',
      digitalSourceType: BY_AI,
    });
    const again = withMade(project, made({ sha256: second }));
    expect(again.path).toBe('pictures/sleeping-fox-2.jpg');
    // Out again, and nothing is left of it.
    expect(withoutMade(project, fox)).toEqual({
      files: [{ path: 'ayr.json', text: expect.stringContaining('"files": []') }, before.files[1]],
    });
    expect(withoutMade(before, fox)).toBe(before);
  });

  it('has its words beside a recording, and takes them along unless somebody wrote into them', () => {
    const words = ' The lamp was awake. ';
    const { project, path } = withMade(work(), voice, { words });
    expect(path).toBe('voices/lamp.mp3');
    expect(said(project, path)).toEqual({
      path,
      transcript: 'voices/lamp.txt',
      digitalSourceType: BY_AI,
    });
    expect(textOf(project, 'voices/lamp.txt')).toBe('The lamp was awake.\n');
    expect(withoutMade(project, voice, { words }).files).toHaveLength(2);
    const changed = {
      files: project.files.map((file) =>
        file.path === 'voices/lamp.txt' ? { path: file.path, text: 'Mine.' } : file
      ),
    };
    expect(textOf(withoutMade(changed, voice, { words }), 'voices/lamp.txt')).toBe('Mine.');
    // Its words need a free name too.
    expect(withMade(work({}, { path: 'voices/Lamp.txt', text: '' }), voice, { words }).path).toBe(
      'voices/lamp-2.mp3'
    );
  });

  it('takes the place of the picture that it was made from, and gives it back', () => {
    const start = withMade(
      work({ cover: { file: 'pictures/sleeping-fox.jpg', alt: 'A fox' } }),
      fox
    );
    const night = made({ sha256: second, description: 'A fox at night.', before: first });
    expect(replaces(start.project, night)).toBe(start.path);
    const change = start.path;
    const next = withMade(start.project, night, { change });
    expect([next.path, placeOf(next.project, first)]).toEqual([start.path, null]);
    // AI made all of both.
    expect(said(next.project, change)).toMatchObject({
      description: 'A fox at night.',
      digitalSourceType: BY_AI,
    });
    expect(listOf(next.project)['cover']).toEqual({ file: change, alt: 'A fox at night.' });
    expect(withoutMade(next.project, night, { change }, next.was)).toEqual(start.project);
    // Another browser knows only what was said when somebody asked for it.
    const file = { ...said(start.project, change)!, description: 'A fox asleep' };
    const known = { ...night, was: { file, alt: 'Our fox' } };
    const elsewhere = withoutMade(next.project, known, { change });
    expect(said(elsewhere, change)).toEqual(file);
    expect(listOf(elsewhere)['cover']).toEqual({ file: change, alt: 'Our fox' });
    expect(withoutMade(next.project, known, { change }, next.was)).toEqual(start.project);
  });

  it('is all from AI when the first one was too, also after that one is out of the work', () => {
    const night = made({ sha256: second, before: first });
    const was = (file: List | null) => ({ ...night, was: { file, alt: '' } });
    const mark = (made: typeof night) => {
      const { project, path } = withMade(work(), made);
      return said(project, path);
    };
    expect(mark(was({ path: 'a.jpg', digitalSourceType: BY_AI }))).toMatchObject({
      digitalSourceType: BY_AI,
    });
    // Whose it was stays with it.
    expect(mark(was({ path: 'a.jpg', creators: [{ name: 'Ann' }] }))).toMatchObject({
      digitalSourceType: PARTLY_BY_AI,
      creators: [{ name: 'Ann' }],
    });
    for (const one of [was(null), night])
      expect(mark(one)).toMatchObject({ digitalSourceType: PARTLY_BY_AI });
  });

  it('never says that AI made a picture of the person', () => {
    const photo = { path: 'photo.jpg', sha256: own };
    const mine: List = {
      path: 'photo.jpg',
      description: 'Our dog',
      digitalSourceType: 'digitalCapture',
      creators: [{ name: 'Ann' }],
      license: { text: 'CC-BY-4.0' },
    };
    const before = work({ files: [mine] }, photo);
    const change = 'photo.jpg';
    const night = made({ sha256: second, before: own });
    const { project, was } = withMade(before, night, { change });
    // It is still partly theirs, under their license.
    expect(said(project, change)).toEqual({
      ...mine,
      description: night.description,
      digitalSourceType: PARTLY_BY_AI,
    });
    expect(withoutMade(project, night, { change }, was)).toEqual(before);
    const known = { ...night, was: { file: mine, alt: '' } };
    expect(withoutMade(project, known, { change })).toEqual(before);
    // Nobody knows what was said about it.
    expect(said(withoutMade(project, night, { change }), change)).toEqual({
      path: change,
      creators: mine['creators'],
      license: mine['license'],
    });
    // A changed copy of one that says nothing says that AI did a part of it.
    expect(said(withMade(work({}, photo), night, { change }).project, change)).toMatchObject({
      digitalSourceType: PARTLY_BY_AI,
    });
  });

  it('stays beside the first one when it is another kind of file', () => {
    const mine = { path: 'photo.webp', creators: [{ name: 'Ann' }], license: { text: 'Mine' } };
    const before = work({ files: [mine] }, { path: 'photo.webp', sha256: own });
    const night = made({ sha256: second, before: own });
    expect(replaces(before, night)).toBeNull();
    const { project, path, was } = withMade(before, night, { change: 'photo.webp' });
    expect([path, was, placeOf(project, own)]).toEqual([
      'pictures/sleeping-fox.jpg',
      null,
      'photo.webp',
    ]);
    expect(said(project, path)).toMatchObject({
      digitalSourceType: PARTLY_BY_AI,
      creators: mine.creators,
      license: mine.license,
    });
    expect(placeOf(withoutMade(project, night, { change: 'photo.webp' }), own)).toBe('photo.webp');
  });

  it.each([
    ['ayrport.org:vite', 'source/public/pictures/sleeping-fox.jpg'],
    ['godot', 'source/pictures/sleeping-fox.jpg'],
  ])('goes to where %s takes its files from', (kind, place) => {
    const built = work(
      {},
      {
        path: 'source/source.json',
        text: JSON.stringify({
          kind,
          'ayrport.org:build': { files: ['pictures/sleeping-fox.jpg'] },
        }),
      }
    );
    const { project, path } = withMade(built, fox);
    expect(path).toBe(place);
    expect(inWork(path)).toBe('pictures/sleeping-fox.jpg');
    // The source has its own list, and only that one can name it (SRC-2).
    const name = path.slice('source/'.length);
    const list = (project: ArtifactProject, path: string) => JSON.parse(textOf(project, path)!);
    expect(list(project, 'ayr.json').files).toEqual(list(built, 'ayr.json').files);
    expect(list(project, 'source/source.json').files).toEqual([
      { path: name, description: fox.description, digitalSourceType: BY_AI },
    ]);
    const read = withMade(project, voice, { words: 'Once upon a time' });
    expect(aboutFile(read.project, read.path)).toMatchObject({
      transcript: read.path.slice('source/'.length).replace('.mp3', '.txt'),
    });
    const gone = withoutMade(read.project, voice, { words: 'Once upon a time' });
    expect(gone.files.map(({ path }) => path)).toEqual(project.files.map(({ path }) => path));
    // What the build has copied isn't the one that somebody changes.
    const copied = { path: 'pictures/sleeping-fox.jpg', sha256: first };
    expect(placeOf({ files: [copied, ...project.files] }, first)).toBe(place);
  });

  it('can’t go in while ayr.json has a mistake, because nothing could say who made it', () => {
    const broken = { files: [{ path: 'ayr.json', text: '{' }] };
    expect(() => withMade(broken, fox)).toThrow('ayr.json has a mistake in it');
  });

  it('knows which pages use it', () => {
    const { project, path } = withMade(work(), fox);
    expect(namedIn(project, path)).toEqual([]);
    const page = { path: 'story.html', text: `<img src="${path}" />` };
    expect(namedIn({ files: [...project.files, page] }, path)).toEqual(['story.html']);
  });
});
