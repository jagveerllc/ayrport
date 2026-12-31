import { sha256 } from '@/shared/utils/sha256';

export type ArtifactRecipe = 'static-v1' | 'web-v1' | 'godot-v1';
export type ArtifactFile = { path: string; text: string } | { path: string; sha256: string };
export interface ArtifactProject {
  kit: 'artifact-v1';
  recipe: ArtifactRecipe;
  starter?: string;
  files: ArtifactFile[];
}

const MiB = 1024 * 1024;
const maxDraft = 2 * MiB;
const maxFile = 64 * MiB;
const maxFiles = 1000;
const maxZip = 256 * MiB;
const encode = (text: string) => new TextEncoder().encode(text);
const decode = (bytes: Uint8Array) =>
  new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes);

// Keep in sync with ArtifactProject.AddPath and ArtifactInventory on the server.
const privateName =
  /^(?:node_modules|id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx|__pycache__|export_credentials\.cfg|ayrport-(?:desktop-)?upload\.py)$|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)$/i;
const device = /^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)/i;
const credentials =
  /(?:^|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:$|[-_.])/i;

export function validPath(path: string): boolean {
  if (!path || path.length > 240) return false;
  const parts = path.split('/');
  const name = parts[parts.length - 1];
  if (
    (!name.includes('.') || /\.(?:json|txt|yaml|yml|ini|env)$/i.test(name)) &&
    credentials.test(name)
  )
    return false;
  return parts.every(
    (part) =>
      /^(?!\.| )(?:[^\p{C}\p{Z}<>:"|?*\\#%]| )+$/u.test(part) &&
      !/[. ]$/.test(part) &&
      !privateName.test(part) &&
      !device.test(part)
  );
}

const record = (value: unknown): value is Record<string, unknown> =>
  !!value && typeof value === 'object' && !Array.isArray(value);

export function isProject(value: unknown): value is ArtifactProject {
  if (
    !record(value) ||
    value['kit'] !== 'artifact-v1' ||
    !['static-v1', 'web-v1', 'godot-v1'].some((recipe) => recipe === value['recipe']) ||
    Object.keys(value).some((key) => !['kit', 'recipe', 'starter', 'files'].includes(key))
  )
    return false;
  const starter = value['starter'];
  if (
    'starter' in value &&
    (typeof starter !== 'string' ||
      starter.length > 80 ||
      !/^[a-z0-9-]+@[1-9][0-9]*$/.test(starter))
  )
    return false;
  const files = value['files'];
  if (!Array.isArray(files) || files.length > maxFiles) return false;
  const paths = new Set<string>();
  const folders = new Map<string, string>();
  let length = 0;
  for (const file of files) {
    if (!record(file) || Object.keys(file).length !== 2) return false;
    const path = file['path'];
    if (typeof path !== 'string' || !validPath(path)) return false;
    const key = path.toLowerCase();
    if (paths.has(key) || folders.has(key)) return false;
    paths.add(key);
    for (let slash = path.indexOf('/'); slash >= 0; slash = path.indexOf('/', slash + 1)) {
      const folder = path.slice(0, slash);
      const lower = folder.toLowerCase();
      if (paths.has(lower) || (folders.has(lower) && folders.get(lower) !== folder)) return false;
      folders.set(lower, folder);
    }
    const hash = file['sha256'];
    if ('sha256' in file) {
      if (typeof hash !== 'string' || !/^[a-f0-9]{64}$/.test(hash)) return false;
    } else {
      const text = file['text'];
      if (
        typeof text !== 'string' ||
        (length += text.length) > maxDraft ||
        text.includes('\0') ||
        /[\uD800-\uDFFF]/u.test(text)
      )
        return false;
    }
  }
  return encode(JSON.stringify(value)).length <= maxDraft;
}

export function projectHashes(project: ArtifactProject): string[] {
  return [...new Set(project.files.flatMap((file) => ('sha256' in file ? [file.sha256] : [])))];
}

export function isSource(project: ArtifactProject) {
  return (
    project.recipe === 'static-v1' || !project.files.some((f) => /^dist(?:\/|$)/i.test(f.path))
  );
}

export function sourceOnly(project: ArtifactProject): ArtifactProject {
  if (project.recipe === 'static-v1') return project;
  return {
    ...project,
    files: project.files.filter((f) => !f.path.toLowerCase().startsWith('dist/')),
  };
}

function checked(project: ArtifactProject): ArtifactProject {
  if (!isSource(project)) throw new Error('The dist folder is reserved for generated files.');
  if (!isProject(project))
    throw new Error('Check file paths, duplicate names and the 2 MiB source text limit.');
  return project;
}

export function putFile(project: ArtifactProject, file: ArtifactFile): ArtifactProject {
  const files = project.files.slice();
  const index = files.findIndex((item) => item.path === file.path);
  if (index < 0) files.push(file);
  else files[index] = file;
  return checked({ ...project, files });
}

export function renameFile(project: ArtifactProject, from: string, to: string): ArtifactProject {
  if (!project.files.some((file) => file.path === from)) throw new Error('Source file not found.');
  return checked({
    ...project,
    files: project.files.map((file) => (file.path === from ? { ...file, path: to } : file)),
  });
}

export function removeFile(project: ArtifactProject, path: string): ArtifactProject {
  return checked({ ...project, files: project.files.filter((file) => file.path !== path) });
}

const manifest = 'project.json';
const readme = 'README.md';
function instructions(project: ArtifactProject): string {
  const step = {
    'static-v1': 'Serve source/ with a local HTTP server and open index.html.',
    'web-v1': 'Build source/ with the web-v1 recipe and serve the generated site.',
    'godot-v1': 'Open source/project.godot with Godot and export a single-threaded Web build.',
  }[project.recipe];
  return [
    '# Ayrport private project',
    '',
    'Keep this archive private. Import the original ZIP to resume editing in Studio.',
    'Extract source/ to edit a copy outside Studio. Keep license files and credits with the project.',
    '',
    'Recipe ' + project.recipe,
    '',
    step,
    '',
  ].join('\n');
}

async function verify(hash: string, blob: Blob) {
  if (!blob.size || blob.size > maxFile || (await sha256(blob)) !== hash)
    throw new Error('A project asset is damaged, empty or exceeds 64 MiB.');
}

/** Include ordinary files for external editors. Never follow references from a mutable draft mid-export. */
export async function exportSource(
  project: ArtifactProject,
  read: (hash: string) => Promise<Blob>
): Promise<File> {
  const snapshot = structuredClone(checked(sourceOnly(project)));
  const entries: Record<string, Uint8Array> = {
    [manifest]: encode(JSON.stringify(snapshot)),
    [readme]: encode(instructions(snapshot)),
  };
  const assets = new Map<string, Uint8Array>();
  let bytes = entries[manifest].length + entries[readme].length;
  for (const file of snapshot.files) {
    let content: Uint8Array;
    if ('text' in file) content = encode(file.text);
    else {
      const previous = assets.get(file.sha256);
      if (previous) content = previous;
      else {
        const blob = await read(file.sha256);
        await verify(file.sha256, blob);
        content = new Uint8Array(await blob.arrayBuffer());
        assets.set(file.sha256, content);
      }
    }
    bytes += content.length;
    if (bytes > maxZip) throw new Error('The private ZIP exceeds 256 MiB.');
    entries['source/' + file.path] = content;
  }
  const { zipSync } = await import('fflate');
  const zip = zipSync(entries, { level: 0, mtime: new Date(2000, 0, 1) });
  if (zip.length > maxZip) throw new Error('The private ZIP exceeds 256 MiB.');
  return new File([zip as BlobPart], 'ayrport-source.zip', { type: 'application/zip' });
}

/** Accept only Studio's bounded, stored private ZIP format. No extraction or script evaluation. */
export async function importSource(
  file: Blob
): Promise<{ project: ArtifactProject; attachments: Map<string, Blob> }> {
  if (!file.size || file.size > maxZip)
    throw new Error('Choose a private project ZIP up to 256 MiB.');
  const { unzipSync } = await import('fflate');
  const paths = new Set<string>();
  let total = 0;
  const entries = unzipSync(new Uint8Array(await file.arrayBuffer()), {
    filter: ({ name, compression, size, originalSize }) => {
      total += size;
      if (
        compression !== 0 ||
        size !== originalSize ||
        total > file.size ||
        paths.has(name) ||
        paths.size >= maxFiles + 2 ||
        (name === manifest
          ? size > maxDraft
          : name === readme
            ? size > 4096
            : !name.startsWith('source/') || !validPath(name.slice(7)) || size > maxFile)
      )
        throw new Error('Unexpected entry in the private project ZIP.');
      paths.add(name);
      return true;
    },
  });
  if (!paths.has(manifest) || !paths.has(readme))
    throw new Error('Choose a ZIP exported from Studio.');
  const metadata = decode(entries[manifest]);
  const project: unknown = JSON.parse(metadata);
  if (
    !isProject(project) ||
    !isSource(project) ||
    JSON.stringify(project) !== metadata ||
    paths.size !== project.files.length + 2
  )
    throw new Error('Invalid private project manifest.');
  const attachments = new Map<string, Blob>();
  for (const item of project.files) {
    const content = entries['source/' + item.path];
    if (!content) throw new Error('A project file is missing.');
    if ('text' in item) {
      if (item.text !== decode(content))
        throw new Error('The source text has changed since export.');
    } else {
      const blob = new Blob([content as BlobPart], { type: 'application/octet-stream' });
      await verify(item.sha256, blob);
      attachments.set(item.sha256, blob);
    }
  }
  return { project, attachments };
}
