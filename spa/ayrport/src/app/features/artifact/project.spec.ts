import { unzipSync, zipSync } from 'fflate';
import { sha256 } from '@/shared/utils/sha256';
import {
  type ArtifactProject,
  exportSource,
  importSource,
  isProject,
  projectHashes,
  putFile,
  removeFile,
  renameFile,
} from './project';

const project: ArtifactProject = {
  kit: 'artifact-v1',
  recipe: 'static-v1',
  starter: 'blank@1',
  files: [{ path: 'index.html', text: 'Hello 🌲' }],
};
const encode = (value: string) => new TextEncoder().encode(value);
describe('Artifact sources', () => {
  it('permits unfinished documents, preserves order and rejects colliding edits', () => {
    const edited = putFile(project, { path: 'script.js', text: '' });
    const renamed = renameFile(edited, 'script.js', 'src/main.js');
    expect(renamed.files[1]).toEqual({ path: 'src/main.js', text: '' });
    expect(putFile(renamed, { path: 'src/main.js', text: 'done' }).files[1]).toEqual({
      path: 'src/main.js',
      text: 'done',
    });
    expect(() => renameFile(edited, 'script.js', 'Index.html')).toThrow();
    expect(() => putFile(renamed, { path: 'Src', text: '' })).toThrow();
    expect(() => putFile(renamed, { path: 'Src/b.js', text: '' })).toThrow();
    expect(() => putFile(renamed, { path: 'Index.HTML/secret.txt', text: '' })).toThrow();
    expect(removeFile(project, 'index.html').files).toEqual([]);
    expect(project.files.length).toBe(1);
  });
  it('enforces private source limits and portable paths', () => {
    for (const path of [
      '.env',
      'foo/../bar',
      'foo//bar',
      'assets/key.pem',
      'foo/aux.txt',
      'a/b.',
      '/x',
      'foo/ x',
      '__pycache__/a',
      'export_credentials.cfg',
      'credentials.json',
      'node_modules/x',
      'id_ed25519',
      'a'.repeat(241),
      '50%.png',
      'c#.html',
      'a\u200bb.js',
      'gnp.\u202ejs',
    ]) {
      expect(() => putFile(project, { path, text: 'a' }), path).toThrow();
    }
    for (const path of ['été.png', '月/満月 (1).ogg', 'sprite@2x.png', 'vendors~main.js']) {
      expect(putFile(project, { path, text: 'a' }).files[1].path).toBe(path);
    }
    expect(isProject({ ...project, starter: 'blank' })).toBe(false);
    expect(isProject({ ...project, recipe: 'run' })).toBe(false);
    expect(isProject({ ...project, prompt: 'private' })).toBe(false);
    expect(
      isProject({ ...project, files: [{ path: 'a', text: 'a', sha256: 'f'.repeat(64) }] })
    ).toBe(false);
    expect(isProject({ ...project, files: [{ path: 'a', text: 'é'.repeat(1024 * 1024) }] })).toBe(
      false
    );
    expect(isProject({ ...project, files: [{ path: 'a', text: '\uD800' }] })).toBe(false);
    expect(isProject({ ...project, files: [{ path: 'a', text: '\0' }] })).toBe(false);
    expect(isProject({ ...project, files: [{ path: 'a', sha256: 'f'.repeat(63) }] })).toBe(false);
  });
  it('exports ordinary text and verified files, pins a snapshot, and verifies reimported bytes', async () => {
    const asset = new Blob([new Uint8Array([0, 255, 7])]);
    const hash = await sha256(asset);
    const source = putFile(putFile(project, { path: 'clip.bin', sha256: hash }), {
      path: 'assets/copy.bin',
      sha256: hash,
    });
    const original = structuredClone(source);
    const read = vi.fn(async () => asset);
    const pending = exportSource(source, read);
    source.files.length = 0;
    const result = await pending;
    expect(read).toHaveBeenCalledTimes(1);
    const entries = unzipSync(new Uint8Array(await result.arrayBuffer()));
    expect(new TextDecoder().decode(entries['source/index.html'])).toBe('Hello 🌲');
    expect(new TextDecoder().decode(entries['README.md'])).toContain('static-v1');
    const restored = await importSource(result);
    expect(restored.project).toEqual(original);
    expect(projectHashes(restored.project)).toEqual([hash]);
    expect(await sha256(restored.attachments.get(hash)!)).toBe(hash);
    await expect(exportSource(original, async () => new Blob(['wrong']))).rejects.toThrow();

    const pack = (changes: Record<string, Uint8Array>, level: 0 | 1 = 0) =>
      new Blob([zipSync({ ...entries, ...changes }, { level }) as BlobPart]);
    for (const path of [
      'source/clip.bin',
      'source/index.html',
      'source/other',
      'source/../other',
    ]) {
      await expect(importSource(pack({ [path]: encode('changed') }))).rejects.toThrow();
    }
    await expect(importSource(pack({}, 1))).rejects.toThrow();
  });
});
