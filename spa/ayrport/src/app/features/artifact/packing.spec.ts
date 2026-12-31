import { strFromU8, strToU8, unzipSync, zipSync } from 'fflate';
import { marksIn, parseList, withFile, withMarks } from './contents';
import { sha256 as hashOf } from '@/shared/utils/sha256';
import { blankProject } from './starter';
import {
  type NamedFile,
  checkFiles,
  cleanFiles,
  openFile,
  openFolder,
  openTemplate,
  packFiles,
  withBuild,
} from './packing';
import {
  type ArtifactProject,
  BUILD,
  CONTENTS,
  SOURCE,
  SOURCE_LIST,
  aboutFile,
  bringFiles,
  buildOf,
  describeFile,
  putFile,
  textOf,
} from './project';

// jsdom has no streams of a Blob, which every browser has.
Blob.prototype.stream ??= function (this: Blob) {
  return new ReadableStream({
    start: async (out) => {
      out.enqueue(new Uint8Array(await this.arrayBuffer()));
      out.close();
    },
  });
};

const about = { title: 'Waves', maker: 'Ada' };
/** A black pixel. */
const picture = Uint8Array.from(
  atob(
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR42mNgAAAAAgAB5Sfe/AAAAABJRU5ErkJggg=='
  ),
  (character) => character.charCodeAt(0)
);
const paths = (project: ArtifactProject) => project.files.map(({ path }) => path).sort();
const list = (project: ArtifactProject, path = CONTENTS) => parseList(textOf(project, path)!)!;

/** A work that has everything it needs. */
const work = (changes: Record<string, unknown> = {}, more: NamedFile[] = []): NamedFile[] => [
  ...blankProject('Waves', 'Ada').files.map((file) => ({
    name: file.path,
    content:
      file.path === CONTENTS
        ? JSON.stringify({
            ...parseList((file as { text: string }).text),
            description: 'The sea at night.',
            cover: { file: 'art/sea.png', alt: 'Waves' },
            ...changes,
          })
        : (file as { text: string }).text,
  })),
  { name: 'art/sea.png', content: new Blob([picture]) },
  ...more,
];

describe('An .ayr file in Studio', () => {
  it('is packed with what is wrong with it, and opened again with the same files', async () => {
    // Who made a file of the source is said in the source's own list.
    const notes = { path: 'notes.txt', digitalSourceType: 'trainedAlgorithmicMedia' };
    const files = work({ 'example.org:mood': { kept: true } }, [
      { name: 'source/source.json', content: JSON.stringify({ kind: 'other', files: [notes] }) },
      { name: 'source/notes.txt', content: 'Private notes' },
    ]);
    const packed = await packFiles(files, {});
    expect(packed.problems.filter(({ level }) => level === 'error')).toEqual([]);
    expect(packed.sourceFiles).toBe(1);
    const opened = await openFile(packed.file!);
    expect(list(opened.project, SOURCE_LIST)['files']).toEqual([expect.objectContaining(notes)]);
    expect(paths(opened.project)).toEqual(files.map(({ name }) => name).sort());
    expect(textOf(opened.project, 'source/notes.txt')).toBe('Private notes');
    expect(list(opened.project)['example.org:mood']).toEqual({ kept: true });
    const kept = opened.project.files.find(({ path }) => path === 'art/sea.png');
    const bytes = opened.attachments.get((kept as { sha256: string }).sha256)!;
    expect(new Uint8Array(await bytes.arrayBuffer())).toEqual(picture);

    // Packed again without a change it is the same version, with its source or without.
    const again = opened.project.files.map((file) => ({
      name: file.path,
      content: 'text' in file ? file.text : opened.attachments.get(file.sha256)!,
    }));
    expect((await checkFiles(again, {})).fingerprint).toBe(packed.fingerprint);
    const bare = await packFiles(again, { withoutSource: true });
    expect(bare.fingerprint).toBe(packed.fingerprint);
    expect(paths((await openFile(bare.file!)).project)).not.toContain('source/notes.txt');
  });

  it('says that a signature stays behind', async () => {
    const { file } = await packFiles(work(), {});
    const signed = zipSync(
      {
        ...unzipSync(new Uint8Array(await file!.arrayBuffer())),
        'META-INF/signatures.xml': strToU8('<signatures/>'),
      },
      { level: 0 }
    );
    const opened = await openFile(new Blob([signed as BlobPart]));
    expect(opened.leftOut).toEqual(['META-INF/signatures.xml']);
    expect(paths(opened.project)).not.toContain('META-INF/signatures.xml');
  });

  it('is refused with a reason for a person, when it isn’t one or breaks a rule', async () => {
    await expect(openFile(new Blob(['Hello']))).rejects.toThrow('This file can’t be opened.');
    const broken = zipSync(
      { mimetype: strToU8('application/vnd.ayrport.ayr+zip'), '../evil.html': strToU8('x') },
      { level: 0 }
    );
    await expect(openFile(new Blob([broken as BlobPart]))).rejects.toThrow(
      /^This file can’t be opened\. (?!.*\[[A-Z]+-\d+\])/
    );
  });

  it('isn’t packed while it has a mistake or looks like it has a password', async () => {
    const missing = await packFiles(work({ entry: 'start.html' }), {});
    expect(missing.file).toBeNull();
    expect(missing.problems.some(({ level }) => level === 'error')).toBe(true);
    const files = work({}, [
      { name: 'config.js', content: `const key = "AKIA${'ABCDEFGHIJKLMNOP'}";` },
    ]);
    const secret = (await checkFiles(files, {})).problems.find(({ allow }) => allow)!;
    expect(secret.level).toBe('error');
    expect((await packFiles(files, { allow: [secret.allow!] })).file).not.toBeNull();
  });

  it('says what pictures tell about somebody, and gives them back without it', async () => {
    const drawing = (of = '') =>
      `<svg xmlns="http://www.w3.org/2000/svg" xmlns:inkscape="http://www.inkscape.org/namespaces/inkscape" viewBox="0 0 9 9"${of}><title>Sea</title></svg>`;
    // The text of a PNG goes after its first part, which ends at byte 33.
    const note = strToU8('Author\0Jane Realname', true);
    const named = [
      picture.slice(0, 33),
      new Uint8Array([0, 0, 0, note.length]),
      strToU8('tEXt'),
      note,
      new Uint8Array(4),
      picture.slice(33),
    ];
    const files = work({}, [
      {
        name: 'art/map.svg',
        content: drawing(' inkscape:export-filename="/home/janerealname/map.png"'),
      },
      { name: 'art/photo.png', content: new Blob(named as BlobPart[]) },
    ]);
    const told = async (some: NamedFile[]) =>
      (await checkFiles(some, {})).problems
        .filter(({ hidden }) => hidden)
        .map(({ entry, level, hidden, removable }) => [entry, level, hidden?.join(), removable]);
    // It is nothing that keeps a work from being packed.
    expect((await packFiles(files, {})).file).not.toBeNull();
    expect(await told(files)).toEqual([
      ['art/map.svg', 'warning', 'home', true],
      ['art/photo.png', 'warning', 'name', true],
    ]);

    const { project, attachments } = await cleanFiles(files.slice(-2));
    const [map, photo] = project.files;
    // Blanks are where it was.
    expect((map as { text: string }).text.replace(/ +>/, '>')).toBe(drawing());
    const content = attachments.get((photo as { sha256: string }).sha256)!;
    const bytes = new Uint8Array(await content.arrayBuffer());
    expect(strFromU8(bytes, true)).not.toContain('Jane');
    expect(bytes.slice(-picture.length + 33)).toEqual(picture.slice(33));
    expect(await told([...work(), { name: photo.path, content }])).toEqual([]);
  });
});

describe('A folder in Studio', () => {
  it('becomes a work under its title and maker, without what a tool left in it', async () => {
    const { project, leftOut } = await openFolder(
      [
        { name: 'start.html', content: '<h1>Waves</h1>' },
        { name: '.git/config', content: 'x' },
        { name: '.env', content: 'KEY=1' },
      ],
      about
    );
    expect(paths(project)).toEqual([CONTENTS, 'start.html']);
    expect(list(project)).toMatchObject({
      title: 'Waves',
      creators: [{ name: 'Ada' }],
      entry: 'start.html',
      content: { audience: 'unknown' },
    });
    expect(leftOut.sort()).toEqual(['.env', '.git/config']);
  });

  it('keeps its own ayr.json, and says when there is nothing to play', async () => {
    const { project } = await openFolder(work({ title: 'Its own' }), about);
    expect(list(project)['title']).toBe('Its own');
    await expect(openFolder([{ name: 'notes.txt', content: 'x' }], about)).rejects.toThrow(
      'There is no page in this folder.'
    );
    await expect(
      openFolder(
        [
          { name: 'index.html', content: '' },
          { name: CONTENTS, content: '{' },
        ],
        about
      )
    ).rejects.toThrow('can’t be read as JSON');
  });

  it('puts what has to be built into source/, and what ayr.json names beside it', async () => {
    const { project } = await openFolder(
      [
        {
          name: CONTENTS,
          content: JSON.stringify({ title: 'Reef', cover: { file: 'cover.png' } }),
        },
        { name: 'cover.png', content: new Blob([picture]) },
        { name: 'project.godot', content: 'config_version=5' },
        { name: 'art/.gdignore', content: '' },
        { name: 'main.gd', content: 'extends Node' },
      ],
      about
    );
    expect(paths(project)).toEqual([
      CONTENTS,
      'cover.png',
      'source/art/.gdignore',
      'source/main.gd',
      'source/project.godot',
      SOURCE_LIST,
    ]);
    expect(buildOf(project)).toEqual({ kind: 'godot', made: [], from: null });
    const web = await openFolder(
      [
        { name: 'index.html', content: '<script type="module" src="/src/main.ts"></script>' },
        { name: 'src/main.ts', content: 'export {};' },
        { name: 'package.json', content: '{}' },
      ],
      about
    );
    expect(buildOf(web.project)?.kind).toBe('ayrport.org:vite');
    expect(web.leftOut).toEqual(['package.json']);
  });

  it('writes the title and the maker of a template so that each kind of file still works', async () => {
    const [title, maker] = ['The title of the work', 'The name of its maker'];
    const template = zipSync({
      [CONTENTS]: strToU8(JSON.stringify({ title, creators: [{ name: maker }] })),
      'project.godot': strToU8(`config/name="${title}"\n`),
      'page.html': strToU8(`<h1>${title}</h1><p>${maker}</p>`),
    });
    const { project } = await openTemplate(new Blob([template as BlobPart]), {
      title: 'A "wave" <b> $& more',
      maker: 'Ada & Co',
    });
    expect(list(project)).toMatchObject({
      title: 'A "wave" <b> $& more',
      creators: [{ name: 'Ada & Co' }],
    });
    expect(textOf(project, 'source/project.godot')).toBe(
      'config/name="A \\"wave\\" <b> $& more"\n'
    );
    expect(textOf(project, 'source/page.html')).toBe(
      '<h1>A &#34;wave&#34; &#60;b&#62; $&#38; more</h1><p>Ada &#38; Co</p>'
    );
  });
});

describe('What a build made', () => {
  const zip = (files: Record<string, string>, level: 0 | 1 = 0) =>
    new Blob([
      zipSync(
        Object.fromEntries(Object.entries(files).map(([name, text]) => [name, strToU8(text)])),
        { level }
      ) as BlobPart,
    ]);
  const project = async () =>
    (
      await openFolder(
        [
          { name: 'project.godot', content: 'config_version=5' },
          { name: 'main.gd', content: 'extends Node' },
        ],
        about
      )
    ).project;

  it('takes the place of what the build before it made, and leaves the source alone', async () => {
    const first = await withBuild(await project(), zip({ 'index.html': '1', 'old.js': '1' }), 'a');
    expect(buildOf(first.project)).toMatchObject({ made: ['index.html', 'old.js'], from: 'a' });
    const second = await withBuild(first.project, zip({ 'index.html': '2' }), 'b');
    expect(paths(second.project)).toEqual([
      CONTENTS,
      'index.html',
      'source/main.gd',
      'source/project.godot',
      SOURCE_LIST,
    ]);
    expect(textOf(second.project, 'index.html')).toBe('2');
    expect(list(second.project, SOURCE_LIST)[BUILD]).toEqual({ from: 'b', files: ['index.html'] });
  });

  it('says that a model wrote a part of it for as long as one wrote a part of the source', async () => {
    const build = async (project: ArtifactProject) =>
      (
        await withBuild(
          project,
          zip({ 'index.html': '1', 'index.js': '1', 'a.svg': '<svg/>' }),
          'a'
        )
      ).project;
    const said = (project: ArtifactProject) => [...marksIn(list(project, CONTENTS))];
    const by = (project: ArtifactProject, mark: string) => {
      const text = JSON.stringify(
        withMarks(list(project, SOURCE_LIST), new Map([['main.gd', mark]]))
      );
      return putFile(project, { path: SOURCE_LIST, text });
    };
    const before = await project();
    expect(said(await build(before))).toEqual([]);
    const built = await build(by(before, 'trainedAlgorithmicMedia'));
    expect(said(built)).toEqual([
      ['index.html', 'compositeWithTrainedAlgorithmicMedia'],
      ['index.js', 'compositeWithTrainedAlgorithmicMedia'],
    ]);
    expect(said(await build(by(built, '')))).toEqual([]);
  });

  it('only copies what the person wrote, beside what a model wrote', async () => {
    const start = await project();
    const own = { 'vendor.js': 'mine()', 'my.svg': '<svg/>', 'words.txt': 'Mine.' };
    const before = Object.entries(own).reduce(
      (now, [name, text]) => putFile(now, { path: `${SOURCE}public/${name}`, text }),
      describeFile(start, 'source/main.gd', { digitalSourceType: 'trainedAlgorithmicMedia' })
    );
    const { project: built } = await withBuild(before, zip({ ...own, 'index.js': '1' }), 'a');
    expect([...marksIn(list(built))]).toEqual([
      ['index.js', 'compositeWithTrainedAlgorithmicMedia'],
    ]);
  });

  it('takes along what is said about a picture that comes through the build as it is', async () => {
    const start = await project();
    const png = String.fromCharCode(0, 1, 2);
    const files = { 'index.js': '1', 'game.pck': png + png, 'pictures/fox.png': png };
    const { project: first } = await withBuild(start, zip(files), 'a');
    const { sha256 } = first.files.find(({ path }) => path === 'pictures/fox.png') as {
      sha256: string;
    };
    const mark = {
      path: 'pictures/fox.png',
      description: 'A fox',
      digitalSourceType: 'trainedAlgorithmicMedia',
    };
    const next = describeFile(
      putFile(first, { path: SOURCE + mark.path, sha256 }),
      SOURCE + mark.path,
      mark
    );
    const { project: built } = await withBuild(next, zip(files), 'b');
    const said = (path: string) => aboutFile(built, path);
    expect(said('pictures/fox.png')).toEqual(mark);
    // The package has the picture in it. The code is nobody's but the person's.
    expect(said('game.pck')).toMatchObject({
      digitalSourceType: 'compositeWithTrainedAlgorithmicMedia',
    });
    expect(said('index.js')).toBeUndefined();
    // What somebody wrote about the copy stays with the next build.
    const own = withFile(list(built, CONTENTS), 'pictures/fox.png', { description: 'My fox' });
    const again = await withBuild(
      putFile(built, { path: CONTENTS, text: JSON.stringify(own) }),
      zip(files),
      'c'
    );
    expect(aboutFile(again.project, 'pictures/fox.png')).toMatchObject({
      description: 'My fox',
      digitalSourceType: 'trainedAlgorithmicMedia',
    });
    // Another picture that somebody brings under this name isn't what the model made.
    const mine = String.fromCharCode(9, 0);
    const brought = bringFiles(again.project, [
      { path: SOURCE + mark.path, sha256: await hashOf(new Blob([strToU8(mine, true)])) },
    ]);
    const last = await withBuild(brought, zip({ ...files, 'pictures/fox.png': mine }), 'd');
    for (const path of ['pictures/fox.png', SOURCE + mark.path]) {
      expect(aboutFile(last.project, path)).toHaveProperty('description');
      expect(aboutFile(last.project, path)).not.toHaveProperty('digitalSourceType');
    }
  });

  it('is refused when it is packed or reaches into the source', async () => {
    const before = await project();
    for (const output of [
      zip({ 'index.html': 'x'.repeat(2000) }, 1),
      zip({ 'source/main.gd': 'x' }),
      zip({ '../index.html': 'x' }),
    ])
      await expect(withBuild(before, output, 'a')).rejects.toThrow('a work can’t have');
    expect(unzipSync(new Uint8Array(await zip({ a: 'b' }).arrayBuffer()))).toHaveProperty('a');
  });
});
