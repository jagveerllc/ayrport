import type { HttpClient } from '@angular/common/http';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import type { ArtifactProject } from './project';

export function blankProject(): ArtifactProject {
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
  <title>Untitled</title>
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
      {
        path: 'ayrport-game.json',
        text: '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}\n',
      },
    ],
  };
}

// The open-source example is copied into the draft once. A stale cache or SPA
// fallback must never silently turn into part of a creator's release.
const ferry = {
  'index.html': '70f38218f61d20d6e6593a24b533688318325cb8a94dac133f63ae52a943c0df',
  'main.js': '5424e5e45228d0fa0bd36325e71356f2cf4af9e888c2b2a213563ac73f020c5d',
  'ayrport-game.json': '9cb143986f3825a881fcb7bbd78583464a9e1ed2df00f617e498c36d865e644b',
};

export async function ferryProject(http: HttpClient): Promise<ArtifactProject> {
  const files = await Promise.all(
    Object.entries(ferry).map(async ([path, digest]) => {
      const bytes = await firstValueFrom(
        http.get('/examples/the-last-ferry/' + path, {
          ...inlineErrors(),
          responseType: 'arraybuffer',
        })
      );
      const hash = await crypto.subtle.digest('SHA-256', bytes);
      const actual = Array.from(new Uint8Array(hash), (byte) =>
        byte.toString(16).padStart(2, '0')
      ).join('');
      if (actual !== digest) throw new Error('Reload Studio to get the latest example.');
      return { path, text: new TextDecoder('utf-8', { fatal: true }).decode(bytes) };
    })
  );
  return { kit: 'artifact-v1', recipe: 'static-v1', starter: 'the-last-ferry@1', files };
}
