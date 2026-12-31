// SPDX-License-Identifier: Apache-2.0
// Vite transforms the creator's modules, never the creator's build configuration.
import { createRequire } from 'node:module';
import { readFile, realpath, readdir } from 'node:fs/promises';
import { dirname, join, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { stripVTControlCharacters } from 'node:util';

const require = createRequire(new URL('../../spa/ayrport/package.json', import.meta.url));
const [root, outDir] = process.argv.slice(2);
// What is wrong, for the person who wrote it: without where this runs, and without the stack.
let reason;
function refuse(text) {
  reason ??= text;
  throw new Error(text);
}
process.on('uncaughtException', (error) => {
  const place = error.loc?.line ? ` (${error.id ?? error.loc.file ?? ''}:${error.loc.line})` : '';
  const text = stripVTControlCharacters(reason ?? error.message + place).replaceAll(root + sep, '');
  process.stderr.write(text + '\n', () => process.exit(1));
});
const ts = require('typescript');
const vite = await import(pathToFileURL(require.resolve('vite')).href);
if (process.version !== 'v24.22.3' || vite.version !== '7.3.8' || ts.version !== '6.0.3')
  throw new Error('The web-v1 toolchain must match the lock.');

const network = /(?:https?:|["'`(])\/\/[a-z0-9]/i;
function local(id) {
  if (!id.startsWith(root + sep)) refuse(`${id} is outside the project.`);
}

for (const name of await readdir(root, { recursive: true })) {
  if (!/\.(?:[cm]?[tj]s|css|html?)$/i.test(name)) continue;
  const text = await readFile(join(root, name), 'utf8');
  if (network.test(text) || /(?:src|href)\s*=\s*["'](?:\/|\.\.\/)|@import\s+["'](?:\/|\.\.\/)|url\(\s*["']?(?:\/|\.\.\/)/i.test(text))
    refuse(`${name} names something outside the project. Use files of the project, with relative paths.`);
}

const modules = {
  name: 'ayrport-local-modules',
  enforce: 'pre',
  async resolveId(id, importer) {
    if (id.startsWith('\0')) return;
    if (id.startsWith('/')) local(id);
    if (!importer || importer.startsWith('\0')) return;
    if (id.startsWith('.')) {
      local(resolve(dirname(importer), id));
    } else if (!id.startsWith('/')) {
      refuse(`Only relative imports are allowed, not “${id}”.`);
    }
  },
  async load(id) {
    if (id.startsWith('\0')) return;
    const source = id.split('?')[0];
    local(await realpath(source));
    if (!source.endsWith('.ts')) return;
    const result = ts.transpileModule(await readFile(source, 'utf8'), {
      fileName: source,
      compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext },
      reportDiagnostics: true,
    });
    const wrong = result.diagnostics.find((diagnostic) => diagnostic.category === ts.DiagnosticCategory.Error);
    if (wrong)
      refuse(`${source}:${wrong.file.getLineAndCharacterOfPosition(wrong.start).line + 1}: ${ts.flattenDiagnosticMessageText(wrong.messageText, ' ')}`);
    return result.outputText;
  },
};

await vite.build({
  root, base: './', configFile: false, envFile: false, envDir: false,
  publicDir: false, logLevel: 'silent', plugins: [modules],
  css: { postcss: {plugins: []} },
  worker: { plugins: () => [modules] },
  build: {
    outDir, modulePreload: {polyfill: false}, target: 'es2022', sourcemap: false, emptyOutDir: false,
    rollupOptions: { onwarn(warning, warn) {
      if (warning.code === 'UNRESOLVED_IMPORT') refuse(warning.message);
      warn(warning);
    } },
  },
});
