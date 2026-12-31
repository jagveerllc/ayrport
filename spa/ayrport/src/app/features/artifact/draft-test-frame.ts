import {
  Component,
  DOCUMENT,
  ElementRef,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { Host } from '@jagveerllc/ayrport-player/messages';
import { APP_CONFIG } from '@/core/instance';
import { admit, enter, forget } from '@/core/work/launch';
import type { DraftTest } from './draft-preview';

/**
 * A draft as it plays, in a frame on an origin of its own. No service answers it: it runs as in a player that keeps
 * nothing, so no test leaves progress or scores behind.
 */
@Component({
  selector: 'app-draft-test-frame',
  styleUrl: './draft-test-frame.css',
  template: `
    <!-- Its rights are those of the format's player (SANDBOX and RIGHTS in core/work/launch.ts). -->
    <iframe
      #frame
      title="Private preview"
      sandbox="allow-scripts allow-same-origin allow-forms allow-pointer-lock"
      allow="autoplay *; fullscreen *; gamepad *; picture-in-picture 'none'"
      referrerpolicy="no-referrer"
    ></iframe>
    @if (problem(); as text) {
      <p class="mt-3 text-sm wrap-anywhere text-danger-fg" role="alert">{{ text }}</p>
    } @else if (!ready()) {
      <p class="mt-3 text-sm text-fg-2" role="status">Starting…</p>
    }
  `,
})
export class DraftTestFrame {
  readonly test = input.required<DraftTest>();
  /** The work is there, or says that it loads. */
  readonly answered = output();
  /** The first mistake of its code that nobody caught. Empty: it starts anew. */
  readonly failed = output<string>();
  private readonly document = inject(DOCUMENT);
  private readonly app = inject(APP_CONFIG).app;
  private readonly frame = viewChild.required<ElementRef<HTMLIFrameElement>>('frame');
  protected readonly ready = signal(false);
  protected readonly problem = signal('');

  constructor() {
    effect((cleanup) => {
      const test = this.test();
      const frame = this.frame().nativeElement;
      let host: Host | undefined;
      this.ready.set(false);
      this.problem.set('');
      this.failed.emit('');
      const admission = admit(frame, test).subscribe({
        next: () => {
          host = new Host({
            frame,
            origin: test.origin,
            player: { name: this.app.name, version: this.app.version },
            language: this.document.documentElement.lang,
            lists: test.contents,
            on: {
              loading: () => this.answered.emit(),
              ready: () => {
                this.answered.emit();
                this.ready.set(true);
              },
              error: ({ kind, file, line }) => {
                if (!this.problem()) this.failed.emit(`${kind} in ${file}, line ${line}.`);
                this.problem.set(
                  `${kind} in ${file}, line ${line}. The browser’s console says more.`
                );
              },
            },
          });
          enter(frame, test);
        },
        error: () => this.problem.set('The test didn’t start. Restart it.'),
      });
      cleanup(() => {
        admission.unsubscribe();
        if (!host) return;
        void host.close();
        forget(this.document, test);
      });
    });
  }
}
