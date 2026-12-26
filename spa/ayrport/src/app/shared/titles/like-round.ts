import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { AuthService } from '@jagveerllc/platform/auth';
import { inlineErrors } from '@jagveerllc/platform/http';
import { ToastService } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { ExploreCard } from '@/features/explore/explore-card';
import { likesOf } from '@/features/games/game-card';
import { Icon } from '../components/icon';

interface Likes {
  liked: boolean | null;
  likes: number;
}

/** The heart of a poem, a graphic or a track. Nothing until its likes are read. */
@Component({
  selector: 'app-like-round',
  imports: [Icon],
  host: { class: 'contents' },
  template: `
    @if (state(); as state) {
      <button
        type="button"
        class="round bare"
        data-testid="like"
        [attr.aria-pressed]="auth.isAuthenticated() ? !!state.liked : null"
        [disabled]="busy()"
        (click)="toggle(state)"
      >
        <app-icon name="heart" [size]="27" [weight]="2.2" [solid]="!!state.liked" />
        <span class="sr-only">{{ label() }}</span>
      </button>
    }
  `,
})
export class LikeRound {
  private readonly http = inject(HttpClient);
  private readonly toast = inject(ToastService);
  protected readonly auth = inject(AuthService);
  /** The title's id. */
  readonly of = input.required<string>();
  protected readonly state = signal<Likes | null>(null);
  protected readonly busy = signal(false);
  protected readonly label = computed(() => {
    const { liked, likes } = this.state()!;
    return [liked ? $localize`Liked` : $localize`Like`, likes && likesOf(likes)]
      .filter(Boolean)
      .join(', ');
  });

  constructor() {
    effect((onCleanup) => {
      const url = `/api/works/${encodeURIComponent(this.of())}/cards`;
      this.auth.userId();
      this.state.set(null);
      const request = this.http.get<ExploreCard[]>(url, inlineErrors()).subscribe({
        next: ([card]) => card && this.state.set({ liked: card.liked, likes: card.counts.likes }),
        error: () => undefined,
      });
      onCleanup(() => request.unsubscribe());
    });
  }

  protected async toggle({ liked }: Likes): Promise<void> {
    if (!this.auth.isAuthenticated()) {
      void this.auth.login();
      return;
    }
    const id = this.of();
    const url = `/api/games/${encodeURIComponent(id)}/like`;
    this.busy.set(true);
    try {
      const state = await firstValueFrom(
        liked
          ? this.http.delete<Likes>(url, inlineErrors())
          : this.http.put<Likes>(url, null, inlineErrors())
      );
      if (id === this.of()) this.state.set(state);
    } catch {
      this.toast.warning($localize`Your like couldn’t be saved. Try again.`);
    } finally {
      this.busy.set(false);
    }
  }
}
