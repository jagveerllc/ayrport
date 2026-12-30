import { artifactLine } from '@/core/artifact';
import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { Shelf } from '@/shared/titles/shelf';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from '../stories/cover';
import type { GameCard } from './game-card';

/** "More like this": other public games that share a label of the main type. Shows nothing when there are none or they can't load. */
@Component({
  selector: 'app-similar-games',
  imports: [CoverComponent, Shelf, TitleTile],
  template: `
    @if (games().length > 0) {
      <app-shelf name="More like this" i18n-name data-testid="similar-games">
        @for (game of games(); track game.id) {
          <app-title-tile
            [link]="['/artifacts', game.id]"
            [name]="game.title"
            [line]="game.artifact ? line(game.artifact) : labels.brief(game.labels)"
            [purchase]="game.purchase"
          >
            <app-cover [card]="game" />
          </app-title-tile>
        }
      </app-shelf>
    }
  `,
})
export class SimilarGamesComponent {
  private readonly http = inject(HttpClient);
  readonly gameId = input.required<string>();
  protected readonly games = signal<GameCard[]>([]);
  protected readonly line = artifactLine;
  protected readonly labels = inject(Instance).labels('game');

  constructor() {
    effect(() => {
      const id = this.gameId();
      this.games.set([]);
      untracked(() => void this.load(id));
    });
  }

  private async load(id: string): Promise<void> {
    try {
      const games = await firstValueFrom(
        this.http.get<GameCard[]>(`/api/games/${encodeURIComponent(id)}/similar`, inlineErrors())
      );
      if (id === this.gameId()) this.games.set(games);
    } catch {
      // A convenience on the page.
    }
  }
}
