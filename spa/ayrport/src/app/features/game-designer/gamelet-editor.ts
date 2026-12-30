import { Component, computed, input, output } from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { GameProject } from './project';

export type Review = 'untested' | 'tested' | 'approved';

@Component({
  selector: 'app-gamelet-editor',
  imports: [FormsModule],
  templateUrl: './gamelet-editor.html',
})
export class GameletEditor {
  readonly project = input.required<GameProject>();
  readonly free = input.required<boolean>();
  readonly review = input.required<Review>();
  readonly blocked = input(false);
  readonly approve = output<boolean>();
  readonly changed = output<GameProject>();
  readonly test = output<void>();
  protected readonly title = computed(() => {
    const { levels, challenge } = this.project();
    return levels.find((level) => level.id === challenge.level)?.name;
  });

  protected challenge(fields: Partial<GameProject['challenge']>) {
    const project = this.project();
    this.changed.emit({ ...project, challenge: { ...project.challenge, ...fields } });
  }
}
