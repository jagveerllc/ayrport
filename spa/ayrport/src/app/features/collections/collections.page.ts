import { HttpClient } from '@angular/common/http';
import { Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, pagedList } from '@jagveerllc/platform/lists';
import { Announcer, LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { typedSearch, typingPause } from '@/shared/utils/typed-search';
import type { Card } from '../works/works';
import { CollectionCardComponent } from './collection-card';
import {
  type CollectionCard,
  CollectionChanges,
  type CollectionPage,
  SavedCollections,
} from './collections';

/** The families of colors that the server sorts collections by, each with one of its colors. */
const COLORS: Record<string, { name: string; shown: string }> = {
  red: { name: $localize`Red`, shown: '#e5162b' },
  orange: { name: $localize`Orange`, shown: '#f58220' },
  yellow: { name: $localize`Yellow`, shown: '#f7cb15' },
  green: { name: $localize`Green`, shown: '#2fa84f' },
  teal: { name: $localize`Teal`, shown: '#17a8a8' },
  blue: { name: $localize`Blue`, shown: '#2f6fed' },
  purple: { name: $localize`Purple`, shown: '#7d48d8' },
  pink: { name: $localize`Pink`, shown: '#f2669c' },
  gray: { name: $localize`Gray`, shown: '#8a8a8e' },
};

/** The parts of the address that are the API's own words. */
const ASKED = ['q', 'kind', 'color', 'mine', 'following', 'sort'];

/** Everybody's collections, to search, sort and shuffle, and the person's own ones. */
@Component({
  imports: [CollectionCardComponent, Icon, LoadErrorComponent, LoadMore, RouterLink],
  templateUrl: './collections.page.html',
})
export class CollectionsPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly announcer = inject(Announcer);
  protected readonly auth = inject(SavedCollections).auth;
  protected readonly kinds = inject(Instance).listed;
  protected readonly params = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  protected readonly typed = typedSearch(() => this.params().get('q') ?? '');
  private readonly pause = typingPause();
  protected readonly kind = computed(() => this.params().get('kind'));
  protected readonly color = computed(() => this.params().get('color'));
  protected readonly mine = computed(() => this.params().get('mine') === 'true');
  protected readonly following = computed(() => this.params().get('following') === 'true');
  protected readonly shuffled = computed(() => this.params().get('sort') === 'shuffle');
  /** Everybody's, with nothing asked for: the first one is large then. */
  protected readonly front = computed(
    () => !ASKED.some((key) => key !== 'sort' && this.params().get(key))
  );

  protected readonly list = pagedList<CollectionCard>({
    fetch: (cursor) => this.read(cursor),
    noun: [$localize`collection`, $localize`collections`],
  });
  protected readonly total = signal(0);
  private readonly found = signal<string[]>([]);
  /** The colors to choose from, always with the chosen one. */
  protected readonly colors = computed(() =>
    Object.entries(COLORS)
      .filter(([key]) => this.found().includes(key) || key === this.color())
      .map(([key, color]) => ({ key, ...color }))
  );
  /** Whose the list is. */
  private reader = this.auth.userId();
  /** Goes up with every shuffle, so that all cards are dealt anew. */
  protected readonly deal = signal(0);
  /** A title that the person is about to put into one of their collections. */
  protected readonly candidate = signal<Card | null>(null);

  constructor() {
    const changes = inject(CollectionChanges).count;
    effect(() => {
      this.params();
      this.auth.userId();
      changes();
      untracked(() => void this.load());
    });
    effect(() => {
      const id = this.params().get('add');
      this.auth.userId();
      untracked(() => void this.choose(id));
    });
  }

  /** Searches once typing pauses. */
  protected type(q: string): void {
    this.typed.set(q);
    this.pause.then(() => this.search(q));
  }

  protected search(q: string): void {
    this.pause.cancel();
    void this.router.navigate([], {
      relativeTo: this.route,
      replaceUrl: true,
      queryParamsHandling: 'merge',
      queryParams: { q: q.trim() || null },
    });
  }

  /** Another order each time. */
  protected async shuffle(): Promise<void> {
    if (this.shuffled()) await this.load();
    else
      await this.router.navigate([], {
        relativeTo: this.route,
        queryParamsHandling: 'merge',
        queryParams: { sort: 'shuffle' },
      });
    this.announcer.announce($localize`Shuffled`);
  }

  protected countLine(): string {
    const count = this.total();
    return count === 1 ? $localize`1 collection` : $localize`${count}:count: collections`;
  }

  private async load(): Promise<void> {
    const shuffled = this.shuffled();
    // What shows stays until the next ones are there, but never what somebody else was shown.
    const keep = this.auth.userId() === this.reader;
    this.reader = this.auth.userId();
    if (!keep) {
      this.total.set(0);
      this.found.set([]);
    }
    if ((await this.list.load({ keep })) && shuffled) this.deal.update((n) => n + 1);
  }

  private async read(cursor?: string): Promise<CollectionPage> {
    const version = this.list.version;
    const params: Record<string, string> = cursor ? { cursor } : {};
    for (const key of ASKED) {
      const value = this.params().get(key);
      if (value) params[key] = value;
    }
    const page = await firstValueFrom(
      this.http.get<CollectionPage>('/api/collections', { ...inlineErrors(), params })
    );
    if (version === this.list.version) {
      this.total.set(page.total);
      this.found.set(page.colors);
    }
    return page;
  }

  private async choose(id: string | null): Promise<void> {
    this.candidate.set(null);
    if (!id) return;
    // Without it the list is still there to look at.
    const [card] = await firstValueFrom(
      this.http.post<Card[]>('/api/works/resolve', [id], inlineErrors())
    ).catch(() => []);
    if (id === this.params().get('add')) this.candidate.set(card ?? null);
  }
}
