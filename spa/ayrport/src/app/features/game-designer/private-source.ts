import { unzipSync, zipSync } from 'fflate';
import { sha256 } from '@/shared/utils/sha256';
import { isProject, type LanternProject } from './lantern';

const MiB = 1024 * 1024;
const maxProject = 2 * MiB;
const maxFile = 32 * MiB;
const maxFiles = 1000;
const maxPackage = 256 * MiB;
const manifest = 'project.json';
const digest = /^[a-f0-9]{64}$/;

/** Server references are title-local. Only a verified import brings new bytes into the draft. */
export type Attachments = Set<string> | Map<string, Blob>;

export function retainedFiles(value: unknown): Set<string> {
  if (
    !Array.isArray(value) ||
    value.length > maxFiles ||
    !value.every((hash) => typeof hash === 'string' && digest.test(hash)) ||
    new Set(value).size !== value.length
  )
    throw new Error(
      'The private file list is missing or invalid. Reopen the project after checking the server version.'
    );
  return new Set(value);
}

async function verify(hash: string, blob: Blob) {
  if (!blob.size || blob.size > maxFile || (await sha256(blob)) !== hash)
    throw new Error('A private file is missing, damaged or over 32 MiB. The project is unchanged.');
}

/** Attachments are opaque private data. Keep them out of practice, playable ZIPs and the DOM. */
export async function exportSource(
  project: LanternProject,
  attachments: Attachments,
  read: (hash: string) => Promise<Blob>
): Promise<File> {
  if (!attachments.size)
    return new File([JSON.stringify(project)], 'private-project.json', {
      type: 'application/json',
    });
  const files = [...attachments.keys()].sort();
  const metadata = new TextEncoder().encode(JSON.stringify({ project, files }));
  const entries: Record<string, Uint8Array> = { [manifest]: metadata };
  let bytes = metadata.length;
  for (const hash of files) {
    const blob = attachments instanceof Map ? attachments.get(hash)! : await read(hash);
    bytes += blob.size;
    if (bytes > maxPackage)
      throw new Error('The private ZIP exceeds 256 MiB. Your files remain in the workspace.');
    await verify(hash, blob);
    entries['files/' + hash] = new Uint8Array(await blob.arrayBuffer());
  }
  const zip = zipSync(entries, { level: 0 });
  if (zip.length > maxPackage)
    throw new Error('The private ZIP exceeds 256 MiB. Your files remain in the workspace.');
  return new File([zip as BlobPart], 'private-project.zip', { type: 'application/zip' });
}

const parse = (bytes: Uint8Array) =>
  JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));

/** Only our uncompressed entries can be read. Bound names, counts and total allocation in the
 * filter before fflate copies each entry. Never interpret a path or extract to the filesystem. */
export async function importSource(
  file: File
): Promise<{ project: LanternProject; attachments: Map<string, Blob> }> {
  const archive = /\.zip$/i.test(file.name);
  if (!file.size || file.size > (archive ? maxPackage : maxProject))
    throw new Error('Invalid file size.');
  const bytes = new Uint8Array(await file.arrayBuffer());
  const attachments = new Map<string, Blob>();
  if (!archive) {
    const project: unknown = parse(bytes);
    if (!isProject(project)) throw new Error('Invalid project.');
    return { project, attachments };
  }
  let total = 0;
  const paths = new Set<string>();
  const entries = unzipSync(bytes, {
    filter: ({ name, compression, size, originalSize }) => {
      total += size;
      if (
        compression !== 0 ||
        !size ||
        size !== originalSize ||
        total > bytes.length ||
        paths.has(name) ||
        paths.size >= maxFiles + 1 ||
        (name === manifest
          ? size > maxProject
          : !/^files\/[a-f0-9]{64}$/.test(name) || size > maxFile)
      )
        throw new Error('Invalid private ZIP entry.');
      paths.add(name);
      return true;
    },
  });
  const { project, files } = parse(entries[manifest]);
  const hashes = retainedFiles(files);
  if (!isProject(project) || hashes.size + 1 !== paths.size)
    throw new Error('Invalid private project.');
  for (const hash of hashes) {
    const content = entries['files/' + hash];
    if (!content) throw new Error('Missing private file.');
    const blob = new Blob([content as BlobPart], { type: 'application/octet-stream' });
    await verify(hash, blob);
    attachments.set(hash, blob);
  }
  return { project, attachments };
}
