import { Component, input } from '@angular/core';

@Component({
  selector: 'app-remix-credit',
  host: { class: 'notice notice-info mt-4 block text-sm' },
  template: `
    <div>
      <strong
        >Permanent remix credit · <bdi>{{ credit() }}</bdi></strong
      >
      <p class="mt-1">
        Publish for free on this Ayrport only. No sales, tips, further remix offers or sending the
        source to AI. These terms still apply after replacing or restoring a version and when
        copying by hand.
      </p>
    </div>
  `,
})
export class RemixCredit {
  readonly credit = input.required<string>();
}
