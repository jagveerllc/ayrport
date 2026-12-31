import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import type { Workspace } from '@/api/types';
import type { ArtifactProject } from './project';

/** Whom a new title's file names: the Team, or in a Personal workspace the name that everyone sees. */
export const makerOf = (workspace: Workspace, me: ProfileSummary | null): string =>
  workspace.kind === 'Team' || !me ? workspace.name : profileName(me);

const inHtml = (text: string) =>
  text.replace(/[&<]/g, (character) => (character === '&' ? '&amp;' : '&lt;'));

/**
 * A page to write on. Whom it is for and how it can be used stays open, because only its maker knows. The server adds the
 * `id` and the list of files, and a plain cover until there is one.
 */
export function blankProject(title: string, maker: string): ArtifactProject {
  const contents = {
    format: '0.9',
    version: '1.0.0',
    title,
    description: 'Say here what it is, so that people know what to expect.',
    language: 'en',
    creators: [{ name: maker }],
    color: '#295789',
    entry: 'index.html',
    content: { audience: 'unknown', notes: [] },
    accessibility: { features: ['unknown'], hazards: ['unknown'], controls: ['unknown'] },
  };
  return {
    kit: 'artifact-v1',
    recipe: 'static-v1',
    starter: 'blank@1',
    files: [
      {
        path: 'index.html',
        text: `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width,initial-scale=1">
  <title>${inHtml(title)}</title>
  <link rel="stylesheet" href="style.css">
</head>
<body>
  <main>
    <h1>Hello, world.</h1>
    <button type="button">Change the light</button>
  </main>
  <script src="main.js"></script>
</body>
</html>
`,
      },
      {
        path: 'style.css',
        text: `body {
  margin: 0;
  min-height: 100dvh;
  display: grid;
  place-items: center;
  text-align: center;
  font: 1rem system-ui, sans-serif;
  color: #fff;
  background: radial-gradient(at bottom left, #295789, #141334);
}
body.dawn { background: radial-gradient(at bottom left, #ba4433, #412049); }
h1 { font: 500 clamp(2rem, 10vw, 5rem) Georgia, serif; }
button {
  padding: .85rem 1.25rem;
  font: inherit;
  color: inherit;
  background: transparent;
  border: 1px solid;
  border-radius: 2rem;
  cursor: pointer;
}
`,
      },
      {
        path: 'main.js',
        text: `document.querySelector('button').addEventListener('click', () => {
  document.body.classList.toggle('dawn');
});
`,
      },
      { path: 'ayr.json', text: JSON.stringify(contents, null, 2) + '\n' },
    ],
  };
}
