// What creators get from Creator Studio: npm run downloads, with -- --check to compare only.
// public/sdk has the sample game, packed from its folder. public/templates has what a new work can start from: the templates of the
// format's command, with words in the place of the title and the maker that Studio replaces.
import { mkdir, mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pack } from '@jagveerllc/ayrport-file';
import { zipSync } from 'fflate';
import { TEMPLATES, create } from '../node_modules/ayrport-command/dist/commands/new.js';

const root = new URL('../../../', import.meta.url);
const out = new URL('../public/', import.meta.url);
const sample = new URL('examples/rocket-run/', root);
const check = process.argv.includes('--check');

/** The files of a folder without folders, as `pack` takes them. */
const filesOf = async (folder) =>
  (await readdir(folder)).map((name) => ({ name, read: () => readFile(new URL(name, folder)) }));

// The SDK is in the sample game, and in the API, which puts it into the works that it makes.
const sdk = await readFile(new URL(import.meta.resolve('@jagveerllc/ayrport-sdk')));
const note =
  '// The SDK of the Ayrport format, @jagveerllc/ayrport-sdk. Apache-2.0, https://github.com/jagveerllc/ayr. A copy, never edited here.\n';
for (const [copy, text] of [
  [new URL('ayrport.js', sample), sdk],
  [new URL('backend/Ayrport.Application/Works/ayrport.js', root), Buffer.from(note + sdk)],
]) {
  if (text.equals(await readFile(copy))) continue;
  if (check) throw new Error(`${copy.pathname} is behind the SDK: run npm run downloads`);
  await writeFile(copy, text);
}

async function packSample() {
  const { ok, parts, problems } = await pack(await filesOf(sample));
  if (!ok || problems.length)
    throw new Error(
      problems.map(({ rule, entry, message }) => `${rule} ${entry ?? ''} ${message}`).join('\n')
    );
  return Buffer.from(await new Blob(parts).arrayBuffer());
}

/** The same bytes each time: no ID, names in order and a fixed time. */
async function zipTemplate(name) {
  const folder = await mkdtemp(join(tmpdir(), 'template-'));
  try {
    await create(name, folder, { title: 'The title of the work', maker: 'The name of its maker' });
    const names = (await readdir(folder, { recursive: true, withFileTypes: true }))
      .filter((entry) => entry.isFile())
      .map((entry) =>
        join(entry.parentPath, entry.name)
          .slice(folder.length + 1)
          .replaceAll('\\', '/')
      )
      .sort();
    const entries = {};
    for (const path of names) {
      const bytes = await readFile(join(folder, path));
      entries[path] =
        path === 'ayr.json' ? Buffer.from(bytes.toString().replace(/ {2}"id": .*\n/, '')) : bytes;
    }
    return Buffer.from(zipSync(entries, { level: 9, mtime: new Date(1980, 0, 1) }));
  } finally {
    await rm(folder, { recursive: true });
  }
}

const built = { 'sdk/rocket-run.ayr': await packSample() };
for (const name of Object.keys(TEMPLATES)) built[`templates/${name}.zip`] = await zipTemplate(name);

for (const folder of ['sdk', 'templates']) {
  await mkdir(new URL(folder, out), { recursive: true });
  const there = (await readdir(new URL(folder, out))).map((name) => `${folder}/${name}`);
  const wanted = Object.keys(built).filter((name) => name.startsWith(`${folder}/`));
  if (check) {
    for (const name of new Set([...there, ...wanted]))
      if (!there.includes(name) || !built[name]?.equals(await readFile(new URL(name, out))))
        throw new Error(`public/${name} is behind its source: run npm run downloads`);
  } else {
    for (const name of there) if (!built[name]) await rm(new URL(name, out));
    for (const name of wanted) await writeFile(new URL(name, out), built[name]);
  }
}
