import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Instance } from '@/core/instance';

@Component({
  selector: 'app-creator-tools',
  imports: [RouterLink],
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
          <li>
            Upload the file here, play it, and publish it when you are ready.
            @if (instance.has('apiKeys')) {
              <code>ayrport publish</code> does it from your computer or a build pipeline, with an
              <a class="link" routerLink="/settings/api-keys">API key</a>.
            }
          </li>
        </ol>
        <p class="mt-3 text-sm">
          <a class="link" href="https://ayrport.org/docs/" target="_blank" rel="noopener"
            >Guides, templates and tools of the format</a
          >
        </p>
        <!-- npm run downloads makes it from examples/rocket-run. -->
        <p class="mt-4 border-t border-line pt-3 text-sm text-fg-2">
          <a class="link font-medium" href="/sdk/rocket-run.ayr" download>Sample game</a>: small,
          with saves, a scoreboard, an achievement, a room and a preview. Upload it as it is, or
          open it as a ZIP and read it. You can use and change it freely, under the Apache License
          2.0.
        </p>
      </details>
    }
  `,
})
export class CreatorTools {
  protected readonly instance = inject(Instance);
}
