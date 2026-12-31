import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, inject, input, signal } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatBytes } from '@jagveerllc/platform/i18n';
import { firstValueFrom } from 'rxjs';
import { Icon } from '@/shared/components/icon';
import type { WorkView } from './work-view';

/** The whole work as one file, for whoever may open it. Nothing where its maker didn't allow that. */
@Component({
  selector: 'app-download-work',
  imports: [Icon],
  host: { class: 'block' },
  template: `
    @if (work().download && work().file; as file) {
      <div class="mt-6">
        <button
          type="button"
          class="btn btn-secondary min-h-11"
          data-testid="download"
          [disabled]="busy()"
          (click)="download()"
        >
          <app-icon name="down" [size]="18" />
          <span i18n>Download, {{ size(file.bytes) }}</span>
        </button>
        <p class="mt-2 text-sm text-fg-3">
          <ng-container i18n
            >One .ayr file that you can keep and open anywhere, also offline.</ng-container
          >&ngsp;
          @if (file.license) {
            <ng-container i18n>Its license says what else you may do with it.</ng-container>
          } @else {
            <ng-container i18n>It has no license, so it is for your own use.</ng-container>
          }
        </p>
        @if (problem()) {
          <p class="mt-2 text-danger-fg" role="alert">{{ problem() }}</p>
        }
      </div>
    }
  `,
})
export class DownloadWork {
  private readonly http = inject(HttpClient);
  readonly work = input.required<WorkView>();
  protected readonly size = formatBytes;
  protected readonly busy = signal(false);
  protected readonly problem = signal('');

  protected async download(): Promise<void> {
    this.busy.set(true);
    this.problem.set('');
    try {
      const url = `/api/works/${encodeURIComponent(this.work().id)}/downloads`;
      const { address, name } = await firstValueFrom(
        this.http.post<{ address: string; name: string }>(url, null, inlineErrors())
      );
      // The browser fetches it itself: it can be larger than what a page holds, and go on after a break.
      const link = Object.assign(document.createElement('a'), { href: address, download: name });
      link.click();
    } catch (error) {
      this.problem.set(
        error instanceof HttpErrorResponse && error.status === 404
          ? $localize`It can't be downloaded any more.`
          : $localize`The download couldn't start. Please try again.`
      );
    } finally {
      this.busy.set(false);
    }
  }
}
