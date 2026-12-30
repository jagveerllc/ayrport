import { Component, inject } from '@angular/core';
import { Instance } from '@/core/instance';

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
        @if (instance.has('connectors')) {
          <div class="mt-4 border-t border-line pt-3 text-sm">
            <a class="link font-medium" href="/ayrport-desktop-upload.py" download
              >Desktop uploader</a
            >
            <p class="mt-1 text-fg-2">
              Upload the release folder directly with Python 3.10 or later.
            </p>
          </div>
        }
      </details>
    }
  `,
})
export class CreatorTools {
  protected readonly instance = inject(Instance);
  protected readonly manifest = JSON.stringify(
    { schemaVersion: 3, runtime: 'web', entrypoint: 'index.html' },
    null,
    2
  );
}
