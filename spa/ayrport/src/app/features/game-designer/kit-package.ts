import { zipSync } from 'fflate';
import { sha256 } from '@/shared/utils/sha256';
import { challenge, problems, type GameProject, type Mode } from './project';
import { filePins, kitPins, kitRuntime } from './kit-pins';

const encoder = new TextEncoder();

// The compiler never takes a URL, HTML or executable code from an imported project.
async function read(path: string, hash: string): Promise<Uint8Array> {
  const response = await fetch(path, { credentials: 'omit', redirect: 'error' });
  if (!response.ok || Number(response.headers.get('Content-Length')) > 1024 * 1024)
    throw new Error('The installed game kit is unavailable. Check the site version and try again.');
  const raw = await response.arrayBuffer();
  if (raw.byteLength > 1024 * 1024) throw new Error('The installed game kit is too large.');
  const bytes = encoder.encode(
    new TextDecoder('utf-8', { fatal: true }).decode(raw).replace(/\r\n?/g, '\n')
  );
  if ((await sha256(new Blob([bytes]))) !== hash)
    throw new Error('The game kit changed. Reload Studio before building this version.');
  return bytes;
}

// Object key ordering must survive a PostgreSQL jsonb round trip. Array order is meaningful.
function stable(value: unknown): string {
  return JSON.stringify(value, (_, item) =>
    item && typeof item === 'object' && !Array.isArray(item)
      ? Object.fromEntries(
          Object.keys(item)
            .sort()
            .map((k) => [k, item[k]])
        )
      : item
  );
}

export async function kitPackage(input: GameProject, mode: Mode): Promise<Blob> {
  const project = structuredClone(input);
  const issue = problems(project)[0];
  if (issue) throw new Error(issue);
  const demo = mode === 'full' ? null : challenge(project);
  if (mode === 'standalone' && project.levels.length < 2)
    throw new Error('Keep at least one other level for the full game.');
  const root = '/studio-kit/v1/';
  const [html, launch, runtime, sdk, license, notice] = await Promise.all([
    read(root + 'index.html', filePins.index),
    read(root + 'launch.js', filePins.launch),
    read(root + kitRuntime[project.kit], kitPins[project.kit]),
    read('/sdk/ayrport.v2.js', filePins.sdk),
    read(root + 'LICENSE.txt', filePins.license),
    read(root + 'NOTICE.txt', filePins.notice),
  ]);
  const manifest = {
    schemaVersion: 2,
    runtime: 'web',
    entrypoint: 'index.html',
    engine: 'vanilla-js',
    ...(demo
      ? {
          gamelets: [
            {
              slug: demo.challenge.slug,
              title: demo.levels[0].name,
              objective: demo.challenge.objective,
              durationSeconds: demo.challenge.seconds,
            },
          ],
        }
      : {}),
  };
  const template = new TextDecoder().decode(html);
  function page(full: GameProject | null, sample: GameProject | null): Uint8Array {
    const data = stable({ project: full, demo: sample, standalone: full === null }).replaceAll(
      '<',
      '\\u003c'
    );
    return encoder.encode(template.replace('__KIT_DATA__', () => data));
  }

  const shared = {
    'LICENSE.txt': license,
    'NOTICE.txt': notice,
    'launch.js': launch,
    'runtime.js': runtime,
  };
  const files: Record<string, Uint8Array> = {
    ...shared,
    'ayrport-game.json': encoder.encode(stable(manifest)),
    'ayrport.v2.js': sdk,
    'index.html': page(project, demo),
  };
  if (mode === 'standalone' && demo) {
    // Only the pinned redistributable runtime and the reviewed room may cross this boundary.
    const prefix = 'gamelets/' + demo.challenge.slug + '/';
    for (const [name, bytes] of Object.entries(shared)) files[prefix + name] = bytes;
    files[prefix + 'index.html'] = page(null, demo);
  }
  // ZIP timestamps are local wall times. Use the same civil time in every timezone.
  const ordered = Object.fromEntries(
    Object.keys(files)
      .sort()
      .map((name) => [name, files[name]])
  );
  const zip = zipSync(ordered, { mtime: new Date(2000, 0, 1), level: 0 });
  return new Blob([zip as BlobPart], { type: 'application/zip' });
}
