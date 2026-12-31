import { Component, inject } from '@angular/core';
import { Instance } from '@/core/instance';

/** What people download here to build on their computer. The rest belongs to the format and comes from its guides. */
const TOOLS = [
  {
    // `npm run downloads` makes it from `examples/rocket-run`.
    file: 'sdk/rocket-run.ayr',
    name: 'Sample game',
    use: 'A small game with saves, a scoreboard, an achievement, a room and a preview. Upload it as it is, or open it as a ZIP and read it.',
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
    use: 'Upload a file from your computer. Needs Python 3.10 or later.',
    feature: 'connectors',
  },
];

@Component({
  selector: 'app-creator-tools',
  template: `
    @if (instance.publishes) {
      <details class="card" data-testid="creator-tools">
        <summary class="cursor-pointer card-title">Build on your computer</summary>
        <ol class="mt-4 list-decimal space-y-3 ps-5 text-sm text-fg-2">
          <li>
            Make a folder with your web page and everything it uses, or start with a template: a
            poem, a gallery, a track, a story, a game or a Godot project.
          </li>
          <li>
            Say in its <code>ayr.json</code> what it is: the title, who made it, a cover, whom it is
            for and how people can use it.
          </li>
          <li>
            Test it and pack it into one <code>.ayr</code> file. Leave private notes and passwords
            out: people who may download it can open it.
          </li>
          <li>Upload the file here, play it, and publish it when you are ready.</li>
        </ol>
        <p class="mt-3 text-sm">
          <a class="link" href="https://ayrport.org/docs/" target="_blank" rel="noopener"
            >Guides, templates and tools of the format</a
          >
        </p>
        <h3 class="mt-4 border-t border-line pt-3 text-sm font-medium">Downloads</h3>
        <p class="mt-2 text-sm text-fg-2">Free to use and include, under the Apache License 2.0.</p>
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
}
