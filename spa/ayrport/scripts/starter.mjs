// Angular only accepts assets inside its workspace. Keep the example itself in one place.
import { copyFile, mkdir } from 'node:fs/promises';

const src = new URL('../../../examples/artifacts/the-last-ferry/', import.meta.url);
const out = new URL('../public/examples/the-last-ferry/', import.meta.url);
await mkdir(out, { recursive: true });
for (const name of ['ayrport-game.json', 'index.html', 'main.js']) {
  await copyFile(new URL(name, src), new URL(name, out));
}
