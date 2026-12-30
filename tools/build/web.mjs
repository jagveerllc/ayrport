// SPDX-License-Identifier: Apache-2.0
// Vite transforms the creator's modules, never the creator's build configuration.
import { createRequire } from 'node:module';
import { readFile, realpath, readdir } from 'node:fs/promises';
import { dirname, join, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

const require = createRequire(new URL('../../spa/ayrport/package.json', import.meta.url));
const [root, outDir] = process.argv.slice(2);
const ts = require('typescript');
const vite = await import(pathToFileURL(require.resolve('vite')).href);
if (process.version !== 'v24.22.3' || vite.version !== '7.3.8' || ts.version !== '6.0.3')
  throw new Error('The web-v1 toolchain must match the lock.');

const network = /(?:https?:|["'`(])\/\/[a-z0-9]/i;
function local(id) {
  if (!id.startsWith(root + sep)) throw new Error('Dependency outside project.');
}

for (const name of await readdir(root, { recursive: true })) {
  if (!/\.(?:[cm]?[tj]s|css|html?)$/i.test(name)) continue;
  const text = await readFile(join(root, name), 'utf8');
  if (network.test(text) || /(?:src|href)\s*=\s*["'](?:\/|\.\.\/)|@import\s+["'](?:\/|\.\.\/)|url\(\s*["']?(?:\/|\.\.\/)/i.test(text))
    throw new Error('Use local, relative dependencies.');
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
      throw new Error('Only relative module imports are allowed.' + id);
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
    if (result.diagnostics.some((diagnostic) => diagnostic.category === ts.DiagnosticCategory.Error))
      throw new Error('Invalid TypeScript.');
    return result.outputText;
  },
};

await vite.build({
  root, base: './', configFile: false, envFile: false, envDir: false,
  publicDir: false, logLevel: 'error', plugins: [modules],
  css: { postcss: {plugins: []} },
  worker: { plugins: () => [modules] },
  build: {
    outDir, modulePreload: {polyfill: false}, target: 'es2022', sourcemap: false, emptyOutDir: false,
    rollupOptions: { onwarn(warning, warn) {
      if (warning.code === 'UNRESOLVED_IMPORT') throw new Error('Missing dependency.');
      warn(warning);
    } },
  },
});
