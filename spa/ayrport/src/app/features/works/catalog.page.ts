import { Component, computed, effect, inject, Injectable, signal, untracked } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, RouterLink, Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { toSignal } from '@angular/core/rxjs-interop';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { LabelButtons, LabelSelects } from '@/shared/components/label-filters';
import { typedSearch, typingPause } from '@/shared/utils/typed-search';
import { DailyChallengePanel } from '../explore/daily-challenge';
import { JamBanner } from '../jams/jam-banner';
import { type Card, Library, workPath } from './works';
import { TeamWorks } from './team-works';
import { WorkCard } from './work-card';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';

// In memory only. Returning from a detail page keeps the latest picks, closing the app clears them.
@Injectable({ providedIn: 'root' })
class RecentPicks {
  private ids: string[] = [];
  private user?: string | null;

  choose(cards: Card[], user: string | null): Card | undefined {
    if (this.user !== user) {
      this.ids = [];
      this.user = user;
    }
    const fresh = cards.filter((card) => !this.ids.includes(card.id));
    // When all matches are familiar, bring back the least recently opened one.
    const pick = fresh.length
      ? fresh[Math.floor(Math.random() * fresh.length)]
      : cards.sort((a, b) => this.ids.indexOf(b.id) - this.ids.indexOf(a.id))[0];
    if (pick) this.ids = [pick.id, ...this.ids.filter((id) => id !== pick.id)].slice(0, 12);
    return pick;
  }
}

@Component({
  imports: [
    DailyChallengePanel,
    Icon,
    JamBanner,
    LabelButtons,
    LabelSelects,
    LoadErrorComponent,
    LoadMore,
    RouterLink,
    TeamWorks,
    WorkCard,
  ],
  templateUrl: './catalog.page.html',
})
export class CatalogPage {
  private readonly instance = inject(Instance);
  readonly library = inject(Library);
  readonly route = inject(ActivatedRoute);
  readonly router = inject(Router);
  readonly http = inject(HttpClient);
  readonly available = this.instance.listed;
  /** The kind this page is about. A catalog of everything has none, unless there is only one. */
  readonly active =
    this.available.length === 1
      ? this.available[0]
      : this.available.find((m) => m.kind === this.route.snapshot.data['kind']);
  private readonly known = this.active && this.instance.labels(this.active.kind);
  readonly title = this.active?.label ?? $localize`Discover`;
  readonly params = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  readonly typed = typedSearch(() => this.params().get('q') ?? '');
  private readonly pause = typingPause();
  readonly labels = computed(() => this.known?.chosen(this.params().getAll('label')) ?? []);
  /** Only what people and Teams made whom this person follows. */
  readonly following = computed(() => this.params().get('following') === 'true');
  /** Everything, with nothing searched for. */
  readonly front = computed(
    () =>
      !this.active && !this.following() && !this.params().get('q') && !this.params().get('language')
  );
  /** What is searched for, in the API's words. */
  readonly asked = computed(() => {
    const query: Record<string, string | readonly string[]> = {};
    if (this.labels().length) query['label'] = this.labels();
    for (const key of ['q', 'language']) {
      const value = this.params().get(key);
      if (value) query[key] = value;
    }
    return query;
  });
  readonly works = pagedList<Card>({
    fetch: (cursor) => this.read(this.sort(), cursor),
    noun: [$localize`work`, $localize`works`],
  });
  readonly bylines = signal(false);
  readonly filtersOpen = signal(!!this.params().get('language'));
  readonly sorts = [
    { key: 'new', label: $localize`Newest` },
    { key: 'undiscovered', label: $localize`Undiscovered` },
    { key: 'popular', label: $localize`Popular` },
  ];
  readonly sort = computed(
    () => this.sorts.find((s) => s.key === this.params().get('sort'))?.key ?? 'new'
  );
  readonly picking = signal(false);
  readonly pickNotice = signal('');
  private readonly recent = inject(RecentPicks);
  constructor() {
    effect(() => {
      this.params();
      this.library.auth.userId();
      this.pickNotice.set('');
      this.picking.set(false);
      untracked(() => void this.works.load());
    });
  }
  label(labels: readonly string[]) {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParamsHandling: 'merge',
      queryParams: { label: labels.length ? labels : null },
    });
  }
  /** Searches once typing pauses. */
  type(q: string, language: string) {
    this.typed.set(q);
    this.pause.then(() => this.search(q, language));
  }
  search(q: string, language: string) {
    this.pause.cancel();
    void this.router.navigate([], {
      relativeTo: this.route,
      replaceUrl: true,
      queryParamsHandling: 'merge',
      queryParams: {
        q: q.trim() || null,
        language: language.trim() || null,
      },
    });
  }
  private read(sort: string, cursor?: string) {
    const params: Record<string, string | readonly string[]> = { ...this.asked(), sort };
    if (this.active) params['kind'] = this.active.kind;
    if (this.following()) params['following'] = 'true';
    if (cursor) params['cursor'] = cursor;
    return firstValueFrom(
      this.http.get<Page<Card>>('/api/works', {
        ...inlineErrors(),
        params,
      })
    );
  }

  async surprise() {
    if (this.picking()) return;
    const version = this.works.version;
    this.picking.set(true);
    this.pickNotice.set('');
    try {
      const page = await this.read('surprise');
      if (version !== this.works.version) return;
      const card = this.recent.choose([...page.items], this.library.auth.userId());
      if (!card) {
        this.pickNotice.set($localize`No matching works. Try another search or filter.`);
        return;
      }
      await this.router.navigateByUrl(workPath(card));
    } catch {
      if (version === this.works.version)
        this.pickNotice.set($localize`Could not choose a work. Try again.`);
    } finally {
      if (version === this.works.version) this.picking.set(false);
    }
  }
}
