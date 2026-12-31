import { Component, computed, input, output } from '@angular/core';
import { Dialog, ShareButton } from '@jagveerllc/platform/ui';

/** What the player sees when a work invites a friend into its room: the link, to send however they like. */
@Component({
  selector: 'app-room-invitation',
  imports: [Dialog, ShareButton],
  template: `
    <app-dialog
      heading="Invite a friend"
      i18n-heading
      panelClass="max-w-md"
      testId="room-invitation"
      (closed)="closed.emit()"
    >
      <p class="dialog-body text-sm text-fg-2" i18n>
        The link opens {{ title() }} and brings your friend into this room. They sign in first, and
        need access to the game.
      </p>
      <div class="dialog-footer">
        <button type="button" class="btn btn-ghost" (click)="closed.emit()" i18n>
          Back to game
        </button>
        <app-share-button
          label="Share link"
          i18n-label
          buttonClass="btn btn-primary"
          [title]="title()"
          [text]="text()"
          [url]="url()"
        />
      </div>
    </app-dialog>
  `,
})
export class RoomInvitation {
  readonly title = input.required<string>();
  readonly url = input.required<string>();
  readonly closed = output();
  protected readonly text = computed(() => $localize`Play ${this.title()}:title: with me:`);
}
