import { Component, input } from '@angular/core';
import { ProfileHeader } from '@jagveerllc/platform/profiles';
import { MakerWorks } from './maker-works';

/** `/u/:handle`: the shared profile, which can be followed, blocked and reported, and what they made here. */
@Component({
  selector: 'app-maker-page',
  imports: [MakerWorks, ProfileHeader],
  template: `
    <section class="page">
      <app-profile-header #header [handle]="handle()" />
      @if (header.profile(); as profile) {
        <app-maker-works class="mt-10 block" [maker]="profile.id" />
      }
    </section>
  `,
})
export class MakerPage {
  readonly handle = input.required<string>();
}
