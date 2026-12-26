import { HttpClient } from '@angular/common/http';
import { Component, effect, inject, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '@jagveerllc/platform/auth';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { type Jam, type JamList, entriesOf, whenOf } from './jam';
import { JamForm } from './jam-form';

/** Every game jam, and an operator's way to start one. */
@Component({
  selector: 'app-jams',
  imports: [JamForm, LoadErrorComponent, RouterLink],
  template: `
    <section class="page">
      <header class="mast">
        <div>
          <h1 class="heavy giant" i18n>Game jams</h1>
          <p class="page-subtitle" i18n>Make a game for a theme, then vote for the best.</p>
        </div>
        @if (jams()?.canManage && !creating()) {
          <button type="button" class="btn btn-secondary" (click)="creating.set(true)" i18n>
            New game jam
          </button>
        }
      </header>
      @if (creating()) {
        <app-jam-form class="mb-6" (saved)="created($event)" (cancelled)="creating.set(false)" />
      }
      @if (error(); as error) {
        <app-load-error [message]="error" (retry)="load()" />
      } @else if (jams(); as jams) {
        @if (jams.items.length) {
          <ul class="rows">
            @for (jam of jams.items; track jam.id) {
              <li>
                <a class="rows-link" [routerLink]="['/jams', jam.id]">
                  <span class="rows-name">{{ jam.title }}</span>
                  @if (jam.theme) {
                    <span class="block" i18n>Theme: {{ jam.theme }}</span>
                  }
                  <span class="rows-text">
                    {{ when(jam) }}
                    @if (jam.phase !== 'upcoming') {
                      <span class="block">{{ entries(jam.entries) }}</span>
                    }
                  </span>
                </a>
              </li>
            }
          </ul>
        } @else {
          <p class="text-fg-2" i18n>There is no game jam yet.</p>
        }
      } @else {
        <p class="text-fg-2" role="status" i18n>Loading…</p>
      }
    </section>
  `,
})
export class JamsPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  protected readonly jams = signal<JamList | null>(null);
  protected readonly error = signal('');
  protected readonly creating = signal(false);
  protected readonly when = whenOf;
  protected readonly entries = entriesOf;

  constructor() {
    effect(() => {
      this.auth.userId();
      untracked(() => void this.load());
    });
  }

  protected async load(): Promise<void> {
    this.error.set('');
    try {
      this.jams.set(await firstValueFrom(this.http.get<JamList>('/api/jams', inlineErrors())));
    } catch (failure) {
      this.error.set(errorMessage(failure));
    }
  }

  protected created(jam: Jam): void {
    void this.router.navigate(['/jams', jam.id]);
  }
}
