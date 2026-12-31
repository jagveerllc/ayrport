// What creators download from Creator Studio: npm run downloads, with -- --check to compare only.
// The sample game is packed from its folder, and the uploader is a copy.
import { readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { pack } from '@jagveerllc/ayrport-file';

const root = new URL('../../../', import.meta.url);
const out = new URL('../public/sdk/', import.meta.url);
const sample = new URL('examples/rocket-run/', root);

/** The files of a folder without folders, as `pack` takes them. */
const filesOf = async (folder) =>
  (await readdir(folder)).map((name) => ({ name, read: () => readFile(new URL(name, folder)) }));

const sdk = await readFile(new URL(import.meta.resolve('@jagveerllc/ayrport-sdk')));
if (!sdk.equals(await readFile(new URL('ayrport.js', sample)))) {
  if (process.argv.includes('--check')) throw new Error('The sample game has another SDK.');
  await writeFile(new URL('ayrport.js', sample), sdk);
}

const { ok, parts, problems } = await pack(await filesOf(sample));
if (!ok || problems.length)
  throw new Error(problems.map(({ rule, entry, message }) => `${rule} ${entry ?? ''} ${message}`).join('\n'));
const built = {
  'rocket-run.ayr': Buffer.from(await new Blob(parts).arrayBuffer()),
  'ayrport-upload.mjs': await readFile(new URL('sdk/upload/ayrport-upload.mjs', root)),
};

if (process.argv.includes('--check')) {
  const there = await readdir(out);
  for (const name of new Set([...there, ...Object.keys(built)]))
    if (!there.includes(name) || !built[name]?.equals(await readFile(new URL(name, out))))
      throw new Error(`public/sdk/${name} is behind its source: run npm run downloads`);
} else {
  for (const name of await readdir(out)) if (!built[name]) await rm(new URL(name, out));
  for (const [name, bytes] of Object.entries(built)) await writeFile(new URL(name, out), bytes);
}
