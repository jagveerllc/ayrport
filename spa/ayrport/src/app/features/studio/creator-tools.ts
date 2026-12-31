import { Component, inject } from '@angular/core';
import { Instance } from '@/core/instance';

/** What people download to build on their computer (`sdk/downloads.py` makes the files in `sdk/`). */
const TOOLS = [
  {
    file: 'sdk/ayrport.v2.js',
    name: 'Ayrport SDK',
    use: 'Saves, scores, achievements, rooms and live events for a page with JavaScript.',
  },
  {
    file: 'sdk/ayrport.v2.d.ts',
    name: 'SDK types',
    use: 'The same SDK for TypeScript and code completion.',
  },
  {
    file: 'sdk/ayrport-godot.zip',
    name: 'Godot add-on',
    use: 'Unzip into a Godot 4 project to use the SDK and package Web exports.',
  },
  {
    file: 'sdk/ayrport-sample-game.zip',
    name: 'Sample game',
    use: 'A small game that uses every service. Read it, or upload it as it is.',
  },
  {
    file: 'sdk/ayrport-upload.mjs',
    name: 'Pipeline uploader',
    use: 'Upload from a build pipeline with an API key. Needs Node.js 20 or later.',
  },
  {
    // It signs in as an assistant does.
    file: 'ayrport-desktop-upload.py',
    name: 'Desktop uploader',
    use: 'Upload a release folder from your computer. Needs Python 3.10 or later.',
    feature: 'connectors',
  },
];

@Component({
  selector: 'app-creator-tools',
  template: `
    @if (instance.publishes('game')) {
      <details class="card" data-testid="creator-tools">
        <summary class="cursor-pointer card-title">Build on your computer</summary>
        <h3 class="mt-4 text-sm font-medium">Version 3 release guide</h3>
        <ol class="mt-2 list-decimal space-y-3 ps-5 text-sm text-fg-2">
          <li>
            Put your web page in <code>index.html</code>. Include the scripts and media it uses.
          </li>
          <li>
            Save this declaration as <code>ayrport-game.json</code> beside the page.
            <code class="box mt-2 block p-3 text-xs whitespace-pre-wrap">{{ manifest }}</code>
          </li>
          <li>
            Check every file in the release folder. Remove private notes and credentials. ZIP the
            contents and upload the ZIP in Manage.
          </li>
          <li>Review the saved version and activate it before publishing.</li>
        </ol>
        <h3 class="mt-4 border-t border-line pt-3 text-sm font-medium">Tools</h3>
        <p class="mt-2 text-sm text-fg-2">
          None is needed: anything that runs in a browser works. They are free to use and include,
          under the Apache License 2.0.
        </p>
        <ul class="mt-3 space-y-3 text-sm">
          @for (tool of tools; track tool.file) {
            <li>
              <a class="link font-medium" [href]="'/' + tool.file" download>{{ tool.name }}</a>
              <span class="block text-fg-2">{{ tool.use }}</span>
            </li>
          }
        </ul>
      </details>
    }
  `,
})
export class CreatorTools {
  protected readonly instance = inject(Instance);
  protected readonly tools = TOOLS.filter(({ feature }) => !feature || this.instance.has(feature));
  protected readonly manifest = JSON.stringify(
    { schemaVersion: 3, runtime: 'web', entrypoint: 'index.html' },
    null,
    2
  );
}
