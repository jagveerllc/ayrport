import { zipSync } from 'fflate';
import { sha256 } from '@/shared/utils/sha256';
import { starter } from './lantern';
import { starter as downhill } from './ember';
import { exportSource, importSource, retainedFiles } from './private-source';

const bytes = (text: string) => new TextEncoder().encode(text);
const stored = (files: string[], entries: Record<string, Uint8Array>, level: 0 | 1 = 0) =>
  new File(
    [
      zipSync(
        { 'project.json': bytes(JSON.stringify({ project: starter(), files })), ...entries },
        { level }
      ) as BlobPart,
    ],
    'private-project.zip'
  );

describe('Private game source', () => {
  it('round-trips the full course progression without treating markers as Lantern entities', async () => {
    const project = downhill();
    const file = await exportSource(project, new Set(), vi.fn());
    expect((await importSource(file)).project).toEqual(project);
  });
  it('keeps JSON for a kit-only project and round-trips verified attachments in a separate archive', async () => {
    const project = starter();
    const file = new Blob(['private bytes']);
    const hash = await sha256(file);
    const read = vi.fn(async () => file);
    const plain = await exportSource(project, new Set(), read);
    expect(plain.name).toBe('private-project.json');
    expect((await importSource(plain)).project).toEqual(project);
    expect(read).not.toHaveBeenCalled();

    const packed = await exportSource(project, retainedFiles([hash]), read);
    expect(read).toHaveBeenCalledWith(hash);
    expect(packed.name).toBe('private-project.zip');
    const result = await importSource(packed);
    expect(result.project).toEqual(project);
    expect(await sha256(result.attachments.get(hash)!)).toBe(hash);
    await expect(
      exportSource(project, retainedFiles([hash]), async () => new Blob(['different']))
    ).rejects.toThrow();
  });

  it('rejects missing, mismatched, unlisted and compressed entries before import', async () => {
    const hash = 'a'.repeat(64);
    const data = { ['files/' + hash]: bytes('different') };
    for (const file of [
      stored([hash], {}),
      stored([hash], data),
      stored([], data),
      stored([], {}, 1),
    ])
      await expect(importSource(file)).rejects.toThrow();
    expect(() => retainedFiles([hash, hash])).toThrow();
    expect(() => retainedFiles(undefined)).toThrow();
  });
});
