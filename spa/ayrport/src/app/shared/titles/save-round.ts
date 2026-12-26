import { Component, computed, inject, input } from '@angular/core';
import { ToastService } from '@jagveerllc/platform/ui';
import { type Card, Library } from '@/features/works/works';
import { Icon } from '../components/icon';

/** The round button that keeps a title among the person's saved ones. */
@Component({
  selector: 'app-save-round',
  imports: [Icon],
  host: { class: 'contents' },
  template: `
    <button
      type="button"
      class="round"
      data-testid="save"
      [attr.aria-pressed]="saved()"
      [disabled]="library.busy()"
      (click)="toggle()"
    >
      <app-icon name="save" [size]="icon()" [solid]="saved()" />
      <span class="sr-only">{{ label() }}</span>
    </button>
  `,
})
export class SaveRound {
  protected readonly library = inject(Library);
  private readonly toast = inject(ToastService);
  readonly card = input.required<Card>();
  readonly icon = input(22);
  protected readonly saved = computed(() => this.library.has(this.card().id));
  protected readonly label = computed(() =>
    this.saved()
      ? $localize`Remove bookmark for ${this.card().title}:title:`
      : $localize`Save ${this.card().title}:title:`
  );

  protected async toggle(): Promise<void> {
    await this.library.toggle(this.card());
    const error = this.library.error();
    if (error) this.toast.error(error);
  }
}
