// Names the parts of the app that a page needs in the head of index.html, so that a browser asks for them together. Otherwise each
// part names the next ones, and a first visit waits for a handful of answers one after another. Runs after each build (postbuild).
// Every page needs EVERY. The web server says which one of PAGES it is ($page_parts in its configuration).
import { readFile, writeFile } from 'node:fs/promises';

const EVERY = ['src/app/app.options.ts', 'node_modules/oidc-client-ts/dist/esm/oidc-client-ts.js'];
const PAGES = {
  play: 'src/app/features/works/player.page.ts',
  title: 'src/app/features/works/work-detail.page.ts',
  list: 'src/app/features/works/works.page.ts',
  explore: 'src/app/features/explore/explore.page.ts',
};

const dist = new URL('../dist/ayrport/', import.meta.url);
const { outputs } = JSON.parse(await readFile(new URL('browser-stats.json', dist), 'utf8'));

/** The file that an entry was built into, and every file that this one can't run without. */
function filesOf(entry) {
  const [first] = Object.entries(outputs).find(([, { entryPoint }]) => entryPoint === entry) ?? [];
  if (!first)
    throw new Error(`The build has no file of its own for ${entry} (scripts/page-parts.mjs).`);
  const files = new Set([first]);
  for (const file of files)
    for (const { path, kind, external } of outputs[file].imports)
      if (kind === 'import-statement' && !external) files.add(path);
  return files;
}

const known = filesOf('src/main.ts');
function links(...entries) {
  const files = new Set(entries.flatMap((entry) => [...filesOf(entry)])).difference(known);
  return [...files].map((file) => `<link rel="modulepreload" href="${file}">`).join('');
}

let parts = links(...EVERY);
for (const entry of EVERY) for (const file of filesOf(entry)) known.add(file);
for (const [page, entry] of Object.entries(PAGES))
  parts += `<!--# if expr="$page_parts = ${page}" -->${links(entry)}<!--# endif -->`;

const index = new URL('browser/index.html', dist);
const html = await readFile(index, 'utf8');
if (html.split('</head>').length !== 2) throw new Error('index.html needs one </head>.');
await writeFile(
  index,
  html.replace('</head>', () => `${parts}</head>`)
);
