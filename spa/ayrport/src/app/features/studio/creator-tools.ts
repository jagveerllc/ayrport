import { Component, inject } from '@angular/core';
import { Instance } from '@/core/instance';

interface Tool {
  file: string;
  name: string;
  use: string;
}

const GAME_TOOLS: Tool[] = [
  {
    file: 'sdk/ayrport.v2.js',
    name: 'Game SDK',
    use: 'Saves, scores, achievements, rooms and live events for a JavaScript game.',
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
];

const STORY_TOOLS: Tool = {
  file: 'sdk/ayrport-stories.zip',
  name: 'Story tools',
  use: 'The same as the story editor, for work with files: six examples, a preview and a command that builds the ZIP.',
};

const UPLOADERS: Tool[] = [
  {
    file: 'ayrport-desktop-upload.py',
    name: 'Desktop uploader',
    use: 'Upload a build folder from your computer. Needs Python 3.10 or later.',
  },
  {
    file: 'sdk/ayrport-upload.mjs',
    name: 'Pipeline uploader',
    use: 'Upload from a build pipeline with an API key. Needs Node.js 20 or later.',
  },
];

/** What people download to build a game or a story (`sdk/downloads.py` makes the files). */
@Component({
  selector: 'app-creator-tools',
  template: `
    @if (tools.length) {
      <details class="card" data-testid="creator-tools">
        <summary class="cursor-pointer card-title">Tools for developers</summary>
        <p class="mt-3 text-sm text-fg-2">
          For games and stories that you build on your computer. None is needed: anything that runs
          in a browser works. They are free to use and include, under the Apache License 2.0.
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
  private readonly instance = inject(Instance);
  private readonly games = this.instance.publishes('game');
  private readonly stories = this.instance.publishes('story');

  protected readonly tools = [
    ...(this.games ? GAME_TOOLS : []),
    ...(this.stories ? [STORY_TOOLS] : []),
    // The desktop uploader signs in as an assistant does.
    ...(this.games || this.stories
      ? UPLOADERS.filter((tool) => tool !== UPLOADERS[0] || this.instance.has('connectors'))
      : []),
  ];
}
