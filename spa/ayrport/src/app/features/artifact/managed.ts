import { sha256 } from '@/shared/utils/sha256';
import {
  sourceOnly,
  isProject,
  validPath,
  type ArtifactProject,
  type ArtifactFile,
} from './project';

export const examples = [
  {
    id: 'paper-lighthouse',
    title: 'Paper Lighthouse',
    detail: 'Story · Illustrated chapters and branching paths',
  },
  { id: 'tide-lines', title: 'Tide Lines', detail: 'Poem · Typography and reading cues' },
  {
    id: 'coast-gallery',
    title: 'Coast Gallery',
    detail: 'Images · A collection of layered illustrations',
  },
  { id: 'orbit-studio', title: 'Orbit Studio', detail: 'Animation · A scene in motion' },
  {
    id: 'pulse-garden',
    title: 'Pulse Garden',
    detail: 'Music · An editable score with a visualizer',
  },
  { id: 'tidal-light', title: 'Tidal light', detail: 'Web · TypeScript with lazy loading' },
  { id: 'blank-2d', title: 'Blank 2D', detail: 'Godot · A canvas for a new scene' },
  { id: 'blank-3d', title: 'Blank 3D', detail: 'Godot · A first 3D space' },
  { id: 'platformer-2d', title: 'Platformer', detail: 'Godot · Two playable levels' },
  { id: 'adventure-3d', title: 'Adventure', detail: 'Godot · Explore in 3D' },
];

// The build gateway returns stored entries only. Validate every path before accessing a byte.
// Decoding is data-only. The content is never opened on Studio's origin.
export async function attachOutput(project: ArtifactProject, archive: Blob) {
  const max = 128 * 1024 * 1024;
  if (project.recipe === 'static-v1' || !archive.size || archive.size > max)
    throw new Error('Unexpected build output.');
  const { unzipSync } = await import('fflate');
  const seen = new Set<string>();
  let total = 0;
  const entries = unzipSync(new Uint8Array(await archive.arrayBuffer()), {
    filter: ({ name, compression, size, originalSize }) => {
      total += size;
      if (
        !validPath(name) ||
        !validPath('dist/' + name) ||
        seen.has(name.toLowerCase()) ||
        compression !== 0 ||
        originalSize !== size ||
        size > 64 * 1024 * 1024 ||
        total > archive.size ||
        seen.size >= 1000
      )
        throw new Error('Unexpected file in build.');
      seen.add(name.toLowerCase());
      return true;
    },
  });
  const files: ArtifactFile[] = [];
  const attachments = new Map<string, Blob>();
  if (!Object.hasOwn(entries, 'index.html') || !Object.hasOwn(entries, 'ayrport-game.json'))
    throw new Error('Missing entry point or declaration.');
  for (const [name, bytes] of Object.entries(entries)) {
    const path = 'dist/' + name;
    if (name === 'index.html' || name === 'ayrport-game.json' || !bytes.length) {
      files.push({
        path,
        text: new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes),
      });
    } else {
      const data = new Blob([bytes as BlobPart]);
      const hash = await sha256(data);
      attachments.set(hash, data);
      files.push({ path, sha256: hash });
    }
  }
  const input = sourceOnly(project);
  const next = { ...input, files: [...input.files, ...files] };
  if (!isProject(next)) throw new Error('The combined files exceed the project limits.');
  return { project: next, attachments };
}
