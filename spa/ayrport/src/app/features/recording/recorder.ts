import { Component, DestroyRef, inject, output, signal } from '@angular/core';

/** Only the dedicated top-level document can ask for microphone permission. A take
 * stays local until its creator sends it back to this editor, exactly once. */
@Component({
  selector: 'app-recorder',
  template: `
    @if (active()) {
      <button type="button" class="btn btn-secondary min-h-11" (click)="close()">
        Cancel recording
      </button>
    } @else {
      <button type="button" class="btn btn-secondary min-h-11" (click)="open()">
        Record a take <span class="sr-only">in a new window</span>
      </button>
    }
    <p class="mt-1 text-sm text-fg-2" role="status">{{ message() }}</p>
  `,
})
export class Recorder {
  readonly recorded = output<File>();
  protected readonly active = signal(false);
  protected readonly message = signal('');
  private end?: () => void;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.close());
  }

  protected open() {
    if (this.active()) return;
    if (!window.isSecureContext || !crypto.randomUUID) {
      this.message.set('Recording needs a secure connection. Import a file instead.');
      return;
    }
    const nonce = crypto.randomUUID();
    const child = window.open('/record.html#' + nonce, '_blank', 'popup,width=480,height=640');
    if (!child) {
      this.message.set('Allow this site to open a recording window or import a file instead.');
      return;
    }
    this.active.set(true);
    this.message.set('Use the recording window to start, listen and choose a take.');
    const receive = (event: MessageEvent) => {
      if (event.origin !== location.origin || event.source !== child || event.data?.nonce !== nonce)
        return;
      const file: unknown = event.data.file;
      if (
        !(file instanceof File) ||
        !/^audio\/(webm|ogg|mp4|wav|mpeg)(;|$)/.test(file.type) ||
        !file.size ||
        file.size > 96 * 1024 ** 2
      )
        return;
      this.close();
      this.message.set('Take received.');
      this.recorded.emit(file);
    };
    const check = setInterval(() => {
      if (child.closed) this.close();
    }, 500);
    const leave = () => this.close();
    window.addEventListener('message', receive);
    window.addEventListener('pagehide', leave);
    this.end = () => {
      clearInterval(check);
      window.removeEventListener('message', receive);
      window.removeEventListener('pagehide', leave);
      child.close();
    };
  }

  protected close() {
    this.end?.();
    this.end = undefined;
    this.active.set(false);
    this.message.set('Recording closed. You can import a file instead.');
  }
}
