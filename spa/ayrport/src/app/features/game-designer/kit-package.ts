import { zipSync } from 'fflate';
import { challenge, problems, type LanternProject } from './lantern';
import { filePins, kitPins } from './kit-pins';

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
  const digest = await crypto.subtle.digest('SHA-256', bytes);
  const actual = Array.from(new Uint8Array(digest), (byte) =>
    byte.toString(16).padStart(2, '0')
  ).join('');
  if (actual !== hash)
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

export async function kitPackage(input: LanternProject, includeChallenge: boolean): Promise<Blob> {
  const project = structuredClone(input);
  const issue = problems(project)[0];
  if (issue) throw new Error(issue);
  const demo = includeChallenge ? challenge(project) : null;
  const root = '/studio-kit/v1/';
  const [html, launch, runtime, sdk, license, notice] = await Promise.all([
    read(root + 'index.html', filePins.index),
    read(root + 'launch.js', filePins.launch),
    read(root + 'lantern.js', kitPins[project.kit]),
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
  const data = stable({ project, demo, standalone: false }).replaceAll('<', '\\u003c');
  const index = new TextDecoder().decode(html).replace('__KIT_DATA__', () => data);
  const files: Record<string, Uint8Array> = {
    'LICENSE.txt': license,
    'NOTICE.txt': notice,
    'ayrport-game.json': encoder.encode(stable(manifest)),
    'ayrport.v2.js': sdk,
    'index.html': encoder.encode(index),
    'launch.js': launch,
    'runtime.js': runtime,
  };
  // ZIP timestamps are local wall times. Use the same civil time in every timezone.
  const zip = zipSync(files, { mtime: new Date(2000, 0, 1), level: 0 });
  return new Blob([zip as BlobPart], { type: 'application/zip' });
}
