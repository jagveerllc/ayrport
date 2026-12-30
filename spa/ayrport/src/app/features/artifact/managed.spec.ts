import { unzipSync, zipSync, strToU8 } from 'fflate';
import { describe, it, expect } from 'vitest';
import { attachOutput } from './managed';
import { buildStatic } from './candidate';
import {
  type ArtifactProject,
  sourceOnly,
  exportSource,
  importSource,
  renameFile,
  putFile,
} from './project';

const source: ArtifactProject = {
  kit: 'artifact-v1',
  recipe: 'godot-v1',
  files: [{ path: 'project.godot', text: 'private' }],
};
const output = (name = 'demo.wasm') =>
  new Blob([
    zipSync(
      {
        'index.html': strToU8('<canvas>'),
        [name]: strToU8('wasm'),
        'ayrport-game.json': strToU8('{}'),
      },
      { level: 0 }
    ) as BlobPart,
  ]);
describe('Managed build outputs', () => {
  it('serves and packs only generated files while retaining the source', async () => {
    const { project, attachments } = await attachOutput(source, output());
    expect(sourceOnly(project)).toEqual(source);
    const archive = await exportSource(project, async () => {
      throw new Error('Generated file');
    });
    expect((await importSource(archive)).project).toEqual(source);
    for (const path of ['dist', 'DIST/index.html']) {
      expect(() => renameFile(source, 'project.godot', path)).toThrow(/reserved/);
      expect(() => putFile(source, { path, text: 'example' })).toThrow(/reserved/);
    }
    const blob = await buildStatic(project, async (hash) => attachments.get(hash)!);
    const files = unzipSync(new Uint8Array(await blob.arrayBuffer()));
    expect(Object.keys(files).sort()).toEqual(['ayrport-game.json', 'demo.wasm', 'index.html']);
  });
  it('denies ambiguous and private outputs', async () => {
    for (const name of ['../path', '.env', 'index.HTML'])
      await expect(attachOutput(source, output(name))).rejects.toThrow();
  });
});
