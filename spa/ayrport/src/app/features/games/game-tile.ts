import { artifactLine } from '@/core/artifact';
import { Component, computed, inject, input } from '@angular/core';
import { Instance } from '@/core/instance';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from '../stories/cover';
import { type GameCard, needsNotice } from './game-card';

/** A game in a list of games. What a list adds to each game goes inside: `<app-game-tile …><button …></app-game-tile>`. */
@Component({
  selector: 'app-game-tile',
  imports: [CoverComponent, TitleTile],
  host: { class: 'block min-w-0' },
  template: `
    <app-title-tile
      [link]="['/artifacts', game().id]"
      [name]="game().title"
      [line]="line()"
      [purchase]="game().purchase"
    >
      <app-cover [card]="game()" />
      <ng-container tileExtra>
        @if (notes(); as notes) {
          <p class="tile-line">{{ notes }}</p>
        }
        <ng-content />
      </ng-container>
    </app-title-tile>
  `,
})
export class GameTile {
  private readonly labels = inject(Instance).labels('game');
  readonly game = input.required<GameCard>();
  /** What to know before opening it. */
  protected readonly notes = computed(() => needsNotice(this.game()) && this.game().contentNotes);
  protected readonly line = computed(() => {
    const game = this.game();
    if (needsNotice(game)) return $localize`Mature themes`;
    const label = this.labels.brief(game.labels);
    return game.artifact ? artifactLine(game.artifact, label) : label;
  });
}
