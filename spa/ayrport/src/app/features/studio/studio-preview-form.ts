import { Component, computed, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ConfirmDialogComponent } from '@jagveerllc/platform/ui';
import { Dialog } from '@jagveerllc/platform/ui';
import type { StudioAchievement } from './studio-achievements';

export interface PreviewDetails {
  title: string;
  objective: string;
  durationSeconds: number;
  achievementId: string | null;
}

export interface PreviewDeclaration extends PreviewDetails {
  slug: string;
  mode?: string | null;
}

@Component({
  selector: 'app-studio-preview-form',
  imports: [ConfirmDialogComponent, Dialog, FormsModule],
  templateUrl: './studio-preview-form.html',
})
export class StudioPreviewFormComponent {
  readonly declarations = input.required<PreviewDeclaration[]>();
  readonly slug = input('');
  readonly achievements = input.required<StudioAchievement[]>();
  readonly busy = input(false);
  readonly canSave = input(true);
  readonly error = input('');
  readonly saveDraft = output<string>();
  readonly dismissed = output<void>();

  protected readonly selected = signal('');
  protected readonly entry = computed(() => {
    const slug = this.slug() || this.selected();
    return slug ? this.declarations().find((row) => row.slug === slug) : this.declarations()[0];
  });
  protected readonly award = computed(() => {
    const id = this.entry()?.achievementId;
    return this.achievements().find((item) => item.id === id)?.name ?? id;
  });
  protected readonly confirmDiscard = signal(false);

  hasEdits(): boolean {
    return !!this.selected();
  }

  protected cancel(): void {
    if (this.busy()) return;
    if (this.hasEdits()) this.confirmDiscard.set(true);
    else this.dismissed.emit();
  }

  protected submit(): void {
    const entry = this.entry();
    if (!this.busy() && this.canSave() && entry) this.saveDraft.emit(entry.slug);
  }
}
