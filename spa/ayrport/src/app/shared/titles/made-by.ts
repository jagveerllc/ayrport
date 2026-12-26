import { Component, input } from '@angular/core';
import { type ProfileSummary, ProfileName } from '@jagveerllc/platform/profiles';

/**
 * The name on a title, and the person or Team that publishes it: beside the kind of the title, on a phone below its first
 * screen.
 */
@Component({
  selector: 'app-made-by',
  imports: [ProfileName],
  template: `
    @if (author(); as name) {
      <p dir="auto">{{ name }}</p>
    }
    @if (maker(); as profile) {
      <app-profile-name [profile]="profile" />
    }
  `,
})
export class MadeBy {
  readonly author = input<string | null>();
  readonly maker = input<ProfileSummary | null>();
}
