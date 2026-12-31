import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, inject, input, output, signal } from '@angular/core';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { type StudioWork, WORDS } from './studio-work';

/** Whether people can take a title with them as one file. It is off until its maker turns it on, and saves by itself. */
@Component({
  selector: 'app-studio-download',
  template: `
    <section class="card" aria-labelledby="download-title" data-testid="studio-download">
      <h2 id="download-title" class="section-title">Download</h2>
      @if (work().paid) {
        <p class="mt-2 text-sm text-fg-2">
          A {{ words.name }} with a price can’t be downloaded. People open it here.
        </p>
      } @else {
        <p id="download-help" class="mt-2 text-sm text-fg-2">
          Whoever can open this {{ words.name }} can keep it as one <code>.ayr</code> file, without
          what is in its <code>source</code> folder. What they may do with it besides is up to the
          license in the file. Without one it is for their own use. Nobody can take back a file that
          somebody has.
        </p>
        <label class="mt-3 flex min-h-11 w-fit cursor-pointer items-center gap-3 text-sm text-fg">
          <!-- Not disabled while it is saved: that would drop the keyboard's focus. -->
          <input
            type="checkbox"
            role="switch"
            class="switch"
            aria-describedby="download-help"
            [checked]="saving() ?? !!work().download"
            [disabled]="!canEdit()"
            [attr.aria-disabled]="saving() !== null || null"
            (click)="$event.preventDefault(); change(!work().download)"
          />
          People can download it
        </label>
      }
      @if (error()) {
        <p class="mt-2 text-sm text-danger-fg" role="alert">{{ error() }}</p>
      }
    </section>
  `,
})
export class StudioDownloadComponent {
  private readonly http = inject(HttpClient);
  readonly base = input.required<string>();
  readonly work = input.required<StudioWork>();
  readonly canEdit = input(false);
  /** Reads the title again after somebody else changed it. */
  readonly reread = input.required<() => Promise<unknown>>();
  readonly saved = output<StudioWork>();
  protected readonly words = WORDS;
  /** What is being saved. */
  protected readonly saving = signal<boolean | null>(null);
  protected readonly error = signal('');

  protected async change(download: boolean): Promise<void> {
    if (this.saving() !== null) return;
    this.saving.set(download);
    this.error.set('');
    try {
      const { stateToken, audience } = this.work();
      const change = { stateToken, audience, download };
      this.saved.emit(
        await firstValueFrom(this.http.put<StudioWork>(this.base(), change, inlineErrors()))
      );
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 409) {
        await this.reread()().catch(() => undefined);
        this.error.set('Somebody else just changed this title. Look at it and try again.');
      } else this.error.set(errorMessage(error));
    } finally {
      this.saving.set(null);
    }
  }
}
