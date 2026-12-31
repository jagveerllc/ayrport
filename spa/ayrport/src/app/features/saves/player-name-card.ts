import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';

/** `GET /api/me/player-name`: whether works show who the player is, and the handle that others see. */
export interface PlayerName {
  shown: boolean;
  name: string | null;
}

const URL = '/api/me/player-name';

/** Whether scoreboards and works show the player's name. One choice for every work. */
@Component({
  selector: 'app-player-name-card',
  template: `
    <section class="card" aria-labelledby="player-name-title" data-testid="player-name">
      <h2 id="player-name-title" class="section-title" i18n>Your name in games</h2>
      <p class="mt-2 text-sm text-fg-2" i18n>
        Scoreboards list you as Anonymous until you show your name. Then all of them show your
        profile, also next to earlier scores, and games can show your handle. Each game gets its own
        ID for you.
      </p>
      @if (record(); as current) {
        <label class="mt-3 flex min-h-11 w-fit cursor-pointer items-center gap-3 text-sm text-fg">
          <!-- Not disabled while it is saved: that would drop the keyboard's focus. -->
          <input
            type="checkbox"
            role="switch"
            class="switch"
            [checked]="current.shown"
            [attr.aria-disabled]="busy() || null"
            (click)="$event.preventDefault(); show(!current.shown)"
          />
          <ng-container i18n>Show my name</ng-container>
        </label>
        @if (current.name) {
          <p class="text-sm text-fg-2" i18n>Players see &#64;{{ current.name }}.</p>
        }
      } @else if (loadFailed()) {
        <p class="mt-4 text-sm text-danger-fg" role="alert" i18n>
          This choice could not be loaded.
        </p>
      }
    </section>
  `,
})
export class PlayerNameCardComponent implements OnInit {
  private readonly http = inject(HttpClient);
  protected readonly record = signal<PlayerName | null>(null);
  protected readonly busy = signal(false);
  protected readonly loadFailed = signal(false);

  ngOnInit(): void {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.record.set(await firstValueFrom(this.http.get<PlayerName>(URL, inlineErrors())));
    } catch {
      this.loadFailed.set(true);
    }
  }

  protected async show(shown: boolean): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      this.record.set(await firstValueFrom(this.http.put<PlayerName>(URL, { shown })));
    } catch {
      // The app's own message says why, with a link to choose a handle.
    } finally {
      this.busy.set(false);
    }
  }
}
