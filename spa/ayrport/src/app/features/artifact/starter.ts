import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import type { Workspace } from '@/api/types';
import { inHtml, newContents, printList } from './contents';
import { CONTENTS, type ArtifactProject } from './project';

/** Whom a new title's file names: the Team, or in a Personal workspace the name that everyone sees. */
export const makerOf = (workspace: Workspace, me: ProfileSummary | null): string =>
  workspace.kind === 'Team' || !me ? workspace.name : profileName(me);

/** A page to write on. */
export const blankProject = (title: string, maker: string): ArtifactProject => ({
  files: [
    { path: CONTENTS, text: printList(newContents(title, maker)) },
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
    <h1>${inHtml(title)}</h1>
  </main>
  <script type="module" src="main.js"></script>
</body>
</html>
`,
    },
    {
      path: 'style.css',
      text: `:root { color-scheme: light dark; }
body {
  margin: 0;
  min-height: 100dvh;
  display: grid;
  place-items: center;
  font: 1.125rem/1.5 system-ui, sans-serif;
}
main { padding: 1.5rem; }
`,
    },
    { path: 'main.js', text: '' },
  ],
});
