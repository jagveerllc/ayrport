// Angular only accepts assets inside its workspace. Keep the example itself in one place.
import { copyFile, mkdir } from 'node:fs/promises';

const src = new URL('../../../examples/artifacts/the-last-ferry/', import.meta.url);
const out = new URL('../public/examples/the-last-ferry/', import.meta.url);
await mkdir(out, { recursive: true });
for (const name of ['ayrport-game.json', 'index.html', 'main.js']) {
  await copyFile(new URL(name, src), new URL(name, out));
}

import { readFile, readdir, writeFile } from 'node:fs/promises';

const managed = new URL('../public/examples/managed/', import.meta.url);
await mkdir(managed, { recursive: true });
for (const id of ['tidal-light', 'blank-2d', 'blank-3d', 'platformer-2d', 'adventure-3d']) {
  const type = id === 'tidal-light' ? 'web' : 'godot';
  const folder = new URL('../../../examples/' + type + '-starters/' + id + '/', import.meta.url);
  const files = [];
  for (const file of await readdir(folder, { withFileTypes: true })) {
    if (
      !file.isFile() ||
      !/^[a-zA-Z0-9_-]+\.(?:html|ts|gd|tscn|gd\.uid|godot|json|cfg)$/.test(file.name) ||
      file.name === 'export_credentials.cfg'
    )
      continue;
    files.push({ path: file.name, text: await readFile(new URL(file.name, folder), 'utf8') });
  }
  const entry = type === 'web' ? 'index.html' : 'project.godot';
  files.sort((a, b) =>
    a.path === entry ? -1 : b.path === entry ? 1 : a.path.localeCompare(b.path, 'en')
  );
  if (files[0]?.path !== entry) throw new Error(id + ' has no entry point');
  const project = { kit: 'artifact-v1', recipe: type + '-v1', starter: id + '@1', files };
  await writeFile(new URL(id + '.json', managed), JSON.stringify(project));
}
