import { Component, computed, input } from '@angular/core';

/** The publisher's own page for tips or a shop, on the page of their title; nothing without one. */
@Component({
  selector: 'app-support-link',
  host: { class: 'block' },
  template: `
    @if (host(); as host) {
      <p class="mt-5 text-sm" data-testid="support-link">
        <a
          class="link break-words"
          target="_blank"
          rel="ugc nofollow noopener noreferrer"
          [href]="url()"
          i18n
          >Support the creator on {{ host }}</a
        >&ngsp;<span class="text-fg-3" i18n>(another site, in a new tab)</span>
      </p>
    }
  `,
})
export class SupportLinkComponent {
  readonly url = input<string | null>();
  protected readonly host = computed(() => {
    const url = this.url() ?? '';
    return URL.canParse(url) && url.startsWith('https://') ? new URL(url).host : '';
  });
}
