import { parseList } from './contents';
import {
  type ArtifactProject,
  CONTENTS,
  SOURCE_LIST,
  buildInput,
  buildOf,
  changedFiles,
  isProject,
  pathIssue,
  playedFiles,
  putFile,
  removeFile,
  renameFile,
  textOf,
} from './project';

const project: ArtifactProject = { files: [{ path: 'index.html', text: 'Hello 🌲' }] };
const json = (path: string, value: unknown) => ({ path, text: JSON.stringify(value, null, 2) });

describe('The files of a draft', () => {
  it('can be unfinished, keep their order and never collide', () => {
    const edited = putFile(project, { path: 'script.js', text: '' });
    const renamed = renameFile(edited, 'script.js', 'src/main.js');
    expect(renamed.files[1]).toEqual({ path: 'src/main.js', text: '' });
    expect(putFile(renamed, { path: 'src/main.js', text: 'done' }).files[1]).toEqual({
      path: 'src/main.js',
      text: 'done',
    });
    expect(() => renameFile(edited, 'script.js', 'Index.html')).toThrow();
    expect(() => putFile(renamed, { path: 'Src', text: '' })).toThrow();
    expect(() => putFile(renamed, { path: 'Index.HTML/secret.txt', text: '' })).toThrow();
    // The format lets the case of folders differ, as long as the whole names don't.
    expect(putFile(renamed, { path: 'Src/b.js', text: '' }).files).toHaveLength(3);
    expect(() => putFile(renamed, { path: 'Src/Main.js', text: '' })).toThrow();
    expect(removeFile(project, 'index.html').files).toEqual([]);
    expect(project.files.length).toBe(1);
  });

  it('have names that every computer and the format can have, and none that is for a secret', () => {
    for (const path of [
      '.env',
      'foo/../bar',
      'foo//bar',
      'assets/key.pem',
      'foo/aux.txt',
      'a/b.',
      '/x',
      'foo/ x',
      'credentials.json',
      'node_modules/x',
      'id_ed25519',
      'a'.repeat(241),
      '50%.png',
      'c#.html',
      'a\u200bb.js',
      'gnp.\u202ejs',
      'mimetype',
      'META-INF/x',
      '__ayr/x',
    ]) {
      expect(pathIssue(path), path).not.toBe('');
      expect(() => putFile(project, { path, text: 'a' }), path).toThrow();
    }
    for (const path of ['été.png', '月/満月 (1).ogg', 'sprite@2x.png', 'vendors~main.js']) {
      expect(putFile(project, { path, text: 'a' }).files[1].path).toBe(path);
    }
  });

  it('are what the server takes', () => {
    expect(isProject({ ...project, recipe: 'run' })).toBe(false);
    expect(isProject({ files: [{ path: 'a', text: 'a', sha256: 'f'.repeat(64) }] })).toBe(false);
    expect(isProject({ files: [{ path: 'a', text: 'é'.repeat(1024 * 1024) }] })).toBe(false);
    expect(isProject({ files: [{ path: 'a', text: '\uD800' }] })).toBe(false);
    expect(isProject({ files: [{ path: 'a', text: '\0' }] })).toBe(false);
    expect(isProject({ files: [{ path: 'a', sha256: 'f'.repeat(63) }] })).toBe(false);
    expect(isProject({ files: [{ path: 'a', sha256: 'f'.repeat(64) }] })).toBe(true);
  });

  it('take what ayr.json says about them to a new name, and out when they are gone', () => {
    const work: ArtifactProject = {
      files: [
        json(CONTENTS, {
          title: 'Sea',
          entry: 'index.html?scene=2',
          cover: { file: 'cover.webp', alt: 'Waves' },
          files: [{ path: 'cover.webp', license: { spdx: 'CC0-1.0' } }],
          unknown: 'cover.webp',
        }),
        ...project.files,
        { path: 'cover.webp', sha256: 'a'.repeat(64) },
      ],
    };
    const list = (now: ArtifactProject) => parseList(textOf(now, CONTENTS)!)!;
    const moved = renameFile(work, 'cover.webp', 'art/sea.webp');
    expect(list(moved)).toMatchObject({
      cover: { file: 'art/sea.webp', alt: 'Waves' },
      files: [{ path: 'art/sea.webp', license: { spdx: 'CC0-1.0' } }],
      unknown: 'cover.webp',
    });
    expect(list(renameFile(work, 'index.html', 'start.html'))['entry']).toBe('start.html?scene=2');
    const without = list(removeFile(work, 'cover.webp'));
    expect(without).not.toHaveProperty('cover');
    expect(without['files']).toEqual([]);
    // What can't be read stays as somebody wrote it.
    const broken = { files: [{ path: CONTENTS, text: '{"cover.webp' }, ...work.files.slice(1)] };
    expect(textOf(removeFile(broken, 'cover.webp'), CONTENTS)).toBe('{"cover.webp');
  });

  it('say how they are built, and whether something changed that a build reads or that plays', () => {
    const godot: ArtifactProject = {
      files: [
        json(CONTENTS, { title: 'Sea', entry: 'index.html' }),
        { path: 'index.html', text: 'made' },
        json(SOURCE_LIST, {
          kind: 'godot',
          'ayrport.org:build': { from: 'abc', files: ['index.html'] },
        }),
        { path: 'source/main.gd', text: 'extends Node' },
      ],
    };
    expect(buildOf(godot)).toEqual({ kind: 'godot', made: ['index.html'], from: 'abc' });
    expect(buildOf(project)).toBeNull();
    const script = putFile(godot, { path: 'source/main.gd', text: 'extends Node2D' });
    expect(buildInput(script)).not.toBe(buildInput(godot));
    expect(playedFiles(script)).toBe(playedFiles(godot));
    const title = putFile(godot, json(CONTENTS, { title: 'Ocean', entry: 'index.html' }));
    expect(buildInput(title)).toBe(buildInput(godot));
    expect(playedFiles(title)).toBe(playedFiles(godot));
    const page = putFile(godot, { path: 'index.html', text: 'other' });
    expect(buildInput(page)).toBe(buildInput(godot));
    expect(playedFiles(page)).not.toBe(playedFiles(godot));
    expect(changedFiles(godot, page)).toEqual(['index.html']);
  });
});
