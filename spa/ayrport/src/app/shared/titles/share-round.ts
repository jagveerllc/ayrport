import { Component, inject, input } from '@angular/core';
import { BrowserActions } from '@jagveerllc/platform/measurement';
import { LinkSharing, ToastService } from '@jagveerllc/platform/ui';
import { Icon } from '../components/icon';

/** The round button that shares a title's page. */
@Component({
  selector: 'app-share-round',
  imports: [Icon],
  host: { class: 'contents' },
  template: `
    <button type="button" class="round" (click)="share()" data-testid="share">
      <app-icon name="share" [size]="icon()" />
      <span class="sr-only" i18n>Share</span>
    </button>
  `,
})
export class ShareRound {
  private readonly browserActions = inject(BrowserActions);
  private readonly sharing = inject(LinkSharing);
  private readonly toast = inject(ToastService);
  /** What is shared, for the share sheet. */
  readonly title = input.required<string>();
  /** A path of this app. */
  readonly url = input.required<string>();
  readonly icon = input(22);

  protected async share(): Promise<void> {
    const shared = await this.sharing.share({ title: this.title(), url: this.url() });
    if (shared === 'copied') {
      this.browserActions.count('title_shared');
      this.toast.success($localize`Link copied`);
    }
  }
}
