// SPDX-License-Identifier: Apache-2.0
// Vite transforms the creator's modules, never the creator's build configuration.
import { createRequire } from 'node:module';
import { existsSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { dirname, join, relative, resolve, sep } from 'node:path';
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
const outside = (file) => `${file} names something outside the project.`;
process.on('uncaughtException', (error) => {
  // The runner lets this process read nothing but the project and the compiler.
  if (error.message.includes('Access to this API has been restricted')) reason ??= outside(error.id ?? 'The project');
  const place = error.loc?.line ? ` (${error.id ?? error.loc.file ?? ''}:${error.loc.line})` : '';
  const text = stripVTControlCharacters(reason ?? error.message + place).replaceAll(root + sep, '');
  process.stderr.write(text + '\n', () => process.exit(1));
});
const ts = require('typescript');
const vite = await import(pathToFileURL(require.resolve('vite')).href);
if (process.version !== 'v24.22.3' || vite.version !== '7.3.8' || ts.version !== '6.0.3')
  throw new Error('The web-v1 toolchain must match the lock.');

const inside = (file) => file === root || file.startsWith(root + sep);

const modules = {
  name: 'ayrport-local-modules',
  enforce: 'pre',
  async resolveId(id, importer) {
    if (id.startsWith('\0') || !importer || importer.startsWith('\0')) return;
    if (!/^[./]/.test(id)) refuse(`Only relative imports are allowed, not “${id}”.`);
    // As in Vite, a name that begins with a slash is in the project's folder, or in its public/.
    if (id.startsWith('/') && !inside(id)) {
      if (existsSync(join(root, 'public', id.split(/[?#]/)[0]))) return;
      id = join(root, id);
    }
    const file = resolve(dirname(importer), id);
    if (!inside(file)) refuse(outside(importer));
  },
  async load(id) {
    const source = id.split('?')[0];
    if (id.startsWith('\0') || !source.endsWith('.ts')) return;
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
  // Without these two it looks for a workspace and a tsconfig.json in the folders above, too.
  server: { fs: { allow: [root] } }, esbuild: { tsconfigRaw: '{}' },
  publicDir: 'public', logLevel: 'silent', plugins: [modules],
  css: { postcss: {plugins: []} },
  worker: { plugins: () => [modules] },
  build: {
    outDir, modulePreload: {polyfill: false}, target: 'es2022', sourcemap: false, emptyOutDir: false,
    rollupOptions: { onwarn(warning, warn) {
      if (warning.code === 'UNRESOLVED_IMPORT') refuse(`${warning.id} names ${warning.exporter}, which isn’t in the project.`);
      warn(warning);
    } },
  },
});
