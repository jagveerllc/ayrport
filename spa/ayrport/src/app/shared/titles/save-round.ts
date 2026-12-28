import { Component, Injector, computed, inject, input, untracked } from '@angular/core';
import { ToastService } from '@jagveerllc/platform/ui';
import type { Saves } from '@/core/saves';
import { Library } from '@/features/works/works';
import { Icon } from '../components/icon';

/** The round button that keeps a title, or with `[within]` something else, among what the person saved. */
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
      [disabled]="saves().busy()"
      (click)="toggle()"
    >
      <app-icon name="save" [size]="icon()" [solid]="saved()" />
      <span class="sr-only">{{ label() }}</span>
    </button>
  `,
})
export class SaveRound<T extends { id: string; title: string }> {
  private readonly toast = inject(ToastService);
  private readonly injector = inject(Injector);
  readonly card = input.required<T>();
  readonly within = input<Saves<T>>();
  readonly icon = input(22);
  // The library reads what the person saved, so it is made only where a title needs it.
  protected readonly saves = computed(
    () => this.within() ?? untracked(() => this.injector.get(Library) as unknown as Saves<T>)
  );
  protected readonly saved = computed(() => this.saves().has(this.card().id));
  protected readonly label = computed(() =>
    this.saved()
      ? $localize`Remove bookmark for ${this.card().title}:title:`
      : $localize`Save ${this.card().title}:title:`
  );

  protected async toggle(): Promise<void> {
    const saves = this.saves();
    await saves.toggle(this.card());
    const error = saves.error();
    if (error) this.toast.error(error);
  }
}
