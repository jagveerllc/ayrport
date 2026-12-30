// Node 24. Compile the exact editor code in memory against the deployed assets.
import { strict as assert } from 'node:assert';
import { createRequire } from 'node:module';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { createHash } from 'node:crypto';
import './check-pins.mjs';

const regenerate = process.argv[2] === '--write-fixtures';
const outputPath = regenerate ? undefined : process.argv[2];
if (process.argv.length > 3 || outputPath?.startsWith('-'))
  throw Error('Usage: node test/creation/kits/build.mjs [output.zip | --write-fixtures]');
if (outputPath) await mkdir(dirname(outputPath), { recursive: true });

const spa = new URL('../../../spa/ayrport/', import.meta.url);
const require = createRequire(new URL('package.json', spa));
const { build } = require('esbuild');
const { unzipSync } = require('fflate');
const editor = fileURLToPath(new URL('src/app/features/game-designer/', spa));
const result = await build({
  bundle: true,
  format: 'esm',
  write: false,
  stdin: {
    contents: "export * from './project';export * from './kit-package'",
    resolveDir: editor,
    loader: 'ts',
  },
});
const { kitPackage, starter, challenge, problems } = await import(
  'data:text/javascript;base64,' + Buffer.from(result.outputFiles[0].contents).toString('base64')
);

let tamper = false;
globalThis.fetch = async (url, options) => {
  assert.equal(options.credentials, 'omit');
  assert.equal(options.redirect, 'error');
  assert.match(url, /^\/(studio-kit\/v1\/[a-zA-Z.]+|sdk\/ayrport\.v2\.js)$/);
  return new Response(tamper ? 'other' : await readFile(new URL('public' + url, spa)));
};
const pack = async (data, mode = 'free') =>
  new Uint8Array(await (await kitPackage(data, mode)).arrayBuffer());
const text = (f) => new TextDecoder().decode(f);

for (const kit of ['lantern', 'ember']) {
  const project = starter(kit + '-v1');
  const zip = await pack(project);
  const reversed = JSON.parse(
    JSON.stringify(project, (_, v) =>
      v && typeof v === 'object' && !Array.isArray(v)
        ? Object.fromEntries(Object.entries(v).reverse())
        : v
    )
  );
  assert.deepEqual(await pack(reversed), zip, 'noncanonical ZIP');
  const files = unzipSync(zip);
  const inventory = new URL('../../fixtures/' + kit + '-files.json', import.meta.url);
  const hashes = Object.fromEntries(
    Object.entries(files).map(([name, bytes]) => [
      name,
      createHash('sha256').update(bytes).digest('hex'),
    ])
  );
  if (!regenerate) {
    const expected = JSON.parse(await readFile(inventory, 'utf8'));
    assert.deepEqual(hashes, expected, 'Free build differs from the server conformance fixture');
  }
  assert.deepEqual(Object.keys(files).sort(), [
    'LICENSE.txt',
    'NOTICE.txt',
    'ayrport-game.json',
    'ayrport.v2.js',
    'index.html',
    'launch.js',
    'runtime.js',
  ]);
  assert.equal(JSON.parse(text(files['ayrport-game.json'])).gamelets[0].slug, project.challenge.slug);
  assert.equal(
    JSON.parse(text(unzipSync(await pack(project, 'full'))['ayrport-game.json'])).gamelets,
    undefined
  );
  const sample = challenge(project);
  assert.equal(sample.levels.length, 1);
  const special = structuredClone(project);
  special.levels[0].hint = '</script><script>throw Error(1)</script>$&';
  assert.ok(!text(unzipSync(await pack(special))['index.html']).includes('throw Error(1)</script>'));
  await assert.rejects(pack({ ...project, secret: 'private' }));
  await assert.rejects(pack(sample, 'standalone'));

  const paid = await pack(project, 'standalone');
  const prefix = 'gamelets/' + project.challenge.slug + '/';
  const publicFiles = Object.entries(unzipSync(paid)).filter(([name]) => name.startsWith(prefix));
  assert.deepEqual(publicFiles.map(([name]) => name.slice(prefix.length)).sort(), [
    'LICENSE.txt',
    'NOTICE.txt',
    'index.html',
    'launch.js',
    'runtime.js',
  ]);
  const entry = text(unzipSync(paid)[prefix + 'index.html']);
  const data = JSON.parse(entry.match(/id="game">([\s\S]*?)<\/script>/)[1]);
  assert.deepEqual(data, { project: null, demo: sample, standalone: true });
  const privateEdit = structuredClone(project);
  const locked = privateEdit.levels.find((l) => l.id !== project.challenge.level);
  locked.hint = 'Never include this unpublished route.';
  const updated = unzipSync(await pack(privateEdit, 'standalone'));
  for (const [path, bytes] of publicFiles)
    assert.deepEqual(updated[path], bytes, 'a private change altered public bytes');
  const rejected = JSON.parse(
    await readFile(new URL('../../fixtures/' + kit + '-invalid.json', import.meta.url))
  );
  for (const { at, value } of rejected) {
    const broken = structuredClone(project);
    const parts = at.split('.');
    const prop = parts.pop();
    parts.reduce((item, key) => item[key], broken)[prop] = value;
    assert.ok(problems(broken).length, at);
  }
  tamper = true;
  await assert.rejects(pack(project), /game kit changed/);
  tamper = false;
  console.log(
    kit,
    'verified deterministic ZIP, isolated playable demo, closed project shape and pinned runtime',
    createHash('sha256').update(zip).digest('hex')
  );
  if (regenerate) {
    const ordered = Object.fromEntries(
      Object.keys(hashes)
        .sort()
        .map((name) => [name, hashes[name]])
    );
    await writeFile(inventory, JSON.stringify(ordered, null, 2) + '\n');
  }
  if (outputPath) {
    const output = outputPath + (kit === 'ember' ? '.ember' : '');
    await writeFile(output, zip);
    await writeFile(output + '.json', JSON.stringify(project));
    await writeFile(output + '.paid', paid);
  }
}
