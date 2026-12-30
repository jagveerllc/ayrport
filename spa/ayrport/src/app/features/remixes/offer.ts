import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

/** The server describes the exact subset without sending the editable source. */
export interface Offer {
  grantId: string | null;
  sourceGameId: string;
  releaseId: string;
  kind: 'poem' | 'game';
  title: string;
  slug: string;
  credit: string;
  termsVersion: string;
  terms: string;
  components: string[];
  digest: string;
}

/** Both sides see the same release, manifest and terms before agreeing. */
@Component({
  selector: 'app-remix-offer',
  imports: [RouterLink],
  host: { class: 'grid gap-3 text-sm wrap-anywhere' },
  template: `
    @let item = offer();
    <div>
      <a
        class="link inline-flex min-h-11 items-center"
        [routerLink]="[item.kind === 'poem' ? '/poetry' : '/games', item.sourceGameId]"
        target="_blank"
        rel="noopener"
        i18n
        >Preview published work in a new tab</a
      >
      <p class="text-fg-2" i18n>Release {{ item.releaseId }}</p>
      @if (item.grantId) {
        <p class="mt-1 font-medium" i18n>
          Permanent credit · <bdi>{{ item.credit }}</bdi>
        </p>
      }
    </div>
    <div class="box p-4">
      <strong i18n>Included in this copy</strong>
      <ul class="mt-2 list-disc space-y-1 ps-5">
        @for (part of item.components; track $index) {
          <li>{{ part }}</li>
        }
      </ul>
      <details class="mt-2 text-xs text-fg-2">
        <summary class="cursor-pointer py-2" i18n>Manifest digest</summary>
        <code>{{ item.digest }}</code>
      </details>
    </div>
    <div>
      <strong i18n>Remix terms · {{ item.termsVersion }}</strong>
      <p class="mt-2 whitespace-pre-wrap text-fg-2">{{ item.terms }}</p>
    </div>
  `,
})
export class RemixOffer {
  readonly offer = input.required<Offer>();
}
