import { CATEGORIES, artifactSlug, categoryName } from '@/core/artifact';
import { HttpClient } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  ActivatedRoute,
  NavigationStart,
  type ParamMap,
  Router,
  RouterLink,
} from '@angular/router';
import { finalize, firstValueFrom, skip } from 'rxjs';
import { Announcer, LoadErrorComponent } from '@jagveerllc/platform/ui';
import { AuthService } from '@jagveerllc/platform/auth';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { PageHistory, onReturn } from '@/core/page-history';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { DailyChallengePanel } from '../explore/daily-challenge';
import { Icon } from '@/shared/components/icon';
import { Shelf } from '@/shared/titles/shelf';
import { TitleTile } from '@/shared/titles/title-tile';
import { CoverComponent } from './cover';
import { JamBanner } from '../jams/jam-banner';
import { TeamWorks } from '../works/team-works';
import { FeaturedTitles } from './featured-titles';
import { CatalogTile } from './catalog-tile';
import { LabelButtons, LabelSelects } from '@/shared/components/label-filters';
import { Instance } from '@/core/instance';
import type { Labels } from '@/core/labels';
import { CATALOG_SORTS, DEVICE_FILTERS, type WorkView, formatCount, workPath } from './work-view';
import { inlineErrors } from '@jagveerllc/platform/http';
import { formatRelativeTime } from '@jagveerllc/platform/i18n';

/** `GET /api/me/recent-works`: a work the player started recently and may still play. */
export interface RecentWork {
  work: WorkView;
  lastPlayedAt: string;
}

const MAX_RECENT_SHOWN = 8;
/** The API's limit on a search. */
const MAX_QUERY = 100;
const SEARCH_DELAY_MS = 300;
/** How long the list waits for what stands above it. */
const ABOVE_MS = 1000;
/** What the list shows, as its address says (`?q=`, `?label=`…); null or empty for everything. */
interface CatalogFilter {
  q: string;
  category: string | null;
  /** Only titles of the people and Teams that the person follows. */
  following: boolean;
  labels: readonly string[];
  sort: string;
  device: string | null;
}

function known(options: readonly { key: string }[], key: string | null): string | null {
  return options.some((option) => option.key === key) ? key : null;
}

function filterOf(params: ParamMap, labels: Labels): CatalogFilter {
  return {
    category: artifactSlug(params.get('category')),
    q: (params.get('q') ?? '').trim().slice(0, MAX_QUERY),
    following: params.get('following') === 'true',
    labels: labels.chosen(params.getAll('label')),
    sort: known(CATALOG_SORTS, params.get('sort')) ?? CATALOG_SORTS[0].key,
    device: DEVICE_FILTERS.find((device) => params.get(device.key) === 'true')?.key ?? null,
  };
}

const NO_FILTER: CatalogFilter = {
  q: '',
  category: null,
  following: false,
  labels: [],
  sort: CATALOG_SORTS[0].key,
  device: null,
};

/** The filter in the address and in the API's requests; null for what isn't set. */
function paramsOf(filter: CatalogFilter): Record<string, string | readonly string[] | null> {
  return {
    sort: filter.sort === NO_FILTER.sort ? null : filter.sort,
    category: filter.category,
    following: filter.following ? 'true' : null,
    q: filter.q || null,
    label: filter.labels.length ? filter.labels : null,
    ...Object.fromEntries(
      DEVICE_FILTERS.map(({ key }) => [key, filter.device === key ? 'true' : null])
    ),
  };
}

@Component({
  selector: 'app-works',
  template: `
    <section class="page">
      <header class="mast">
        <h1 class="heavy giant" i18n>Discover</h1>
        <form class="finder" role="search" (submit)="$event.preventDefault(); searchNow()">
          <label class="find">
            <span class="sr-only" i18n>Search artifacts</span>
            <app-icon name="search" [weight]="2.2" />
            <input
              id="catalog-search"
              class="input"
              type="search"
              placeholder="Search artifacts"
              i18n-placeholder
              [attr.aria-describedby]="team() ? 'search-scope' : null"
              autocomplete="off"
              [maxLength]="maxQuery"
              [value]="draft()"
              (input)="onSearch($any($event.target).value)"
            />
          </label>
          @if (auth.isAuthenticated()) {
            <button
              type="button"
              class="chip"
              [attr.aria-pressed]="filter().following"
              (click)="show({ following: !filter().following })"
              i18n
            >
              Following
            </button>
          }
          <button
            type="button"
            class="chip"
            aria-controls="filters"
            [attr.aria-expanded]="filtersOpen()"
            (click)="filtersOpen.set(!filtersOpen())"
          >
            <app-icon name="filter" [size]="18" />
            <ng-container i18n>Filters</ng-container>
          </button>
        </form>
      </header>
      <div class="mb-5 flex flex-wrap gap-2" role="group" aria-label="Category" i18n-aria-label>
        <button
          type="button"
          class="chip"
          [attr.aria-pressed]="!filter().category"
          (click)="show({ category: null })"
          i18n
        >
          All
        </button>
        @for (category of categories(); track category) {
          <button
            type="button"
            class="chip"
            [attr.aria-pressed]="filter().category === category"
            (click)="show({ category })"
          >
            {{ categoryName(category) }}
          </button>
        }
      </div>
      @if (team(); as workspace) {
        <p class="mb-4 text-fg-2 wrap-anywhere" id="search-scope" i18n>
          Search public artifacts and artifacts shared with {{ workspace.name }}.
        </p>
      }
      <div id="filters" class="filters" [hidden]="!filtersOpen()">
        <label>
          <ng-container i18n>Order</ng-container>
          <select
            class="select"
            data-testid="catalog-sort"
            [value]="filter().sort"
            (change)="show({ sort: $any($event.target).value })"
          >
            @for (option of sorts; track option.key) {
              <option [value]="option.key" [selected]="option.key === filter().sort">
                {{ option.label }}
              </option>
            }
          </select>
        </label>
        <app-label-selects
          [named]="true"
          [chosen]="filter().labels"
          (chosenChange)="show({ labels: $event })"
        />
        <label>
          <ng-container i18n>Device</ng-container>
          <select
            id="catalog-device"
            class="select"
            [value]="filter().device || ''"
            (change)="show({ device: $any($event.target).value || null })"
          >
            <option value="" i18n>Any device</option>
            @for (option of devices; track option.key) {
              <option [value]="option.key" [selected]="option.key === filter().device">
                {{ option.label }}
              </option>
            }
          </select>
        </label>
        <label class="col-span-full flex min-h-11 w-fit cursor-pointer items-center gap-2">
          <input
            class="size-5 accent-accent"
            type="checkbox"
            [checked]="mature()"
            (change)="mature.set(!mature())"
          />
          <ng-container i18n>Include titles with mature themes</ng-container>
        </label>
      </div>
      <app-label-buttons [chosen]="filter().labels" (chosenChange)="show({ labels: $event })" />
      @if (!filtered()) {
        <app-featured-titles />
        @if (recent().length) {
          <app-shelf class="mt-0! mb-10" name="Continue" i18n-name data-testid="recent-works">
            @for (item of recent(); track item.work.id) {
              <app-title-tile
                [link]="play(item.work)"
                [name]="item.work.title"
                [language]="item.work.language"
                [line]="played(item.lastPlayedAt)"
              >
                <app-cover [card]="item.work" />
              </app-title-tile>
            }
          </app-shelf>
        }
        @if (!team()) {
          <app-daily-challenge class="mb-8" />
        }
        <app-jam-banner class="mb-8" listed />
      }
      @if (team() && !filter().following) {
        <app-team-works [query]="teamQuery()" />
      }
      <h2
        class="section-title mb-4.5 wrap-anywhere"
        [class.sr-only]="!filtered() && !recent().length && !team()"
        data-testid="catalog-title"
      >
        {{ heading() }}
      </h2>
      @if (works.loading() || !settled()) {
        <p class="text-fg-2" i18n>Loading artifacts…</p>
      } @else if (works.error(); as error) {
        <app-load-error [message]="error" (retry)="works.load()" />
      } @else if (works.items().length === 0 && filtered()) {
        <div class="py-6" role="status">
          <p class="card-title">
            @if (team()) {
              <ng-container i18n>No matching public artifacts</ng-container>
            } @else {
              {{ emptyTitle() }}
            }
          </p>
          <p class="mt-2 text-fg-2" i18n>Try other words or filters, or browse all artifacts.</p>
          <button type="button" class="btn btn-secondary mt-5" (click)="clearSearch()" i18n>
            Show all artifacts
          </button>
        </div>
      } @else if (works.items().length === 0) {
        <div class="py-6">
          <p class="card-title" i18n>No public artifacts yet</p>
          <p class="mt-2 text-fg-2" i18n>Published artifacts appear here.</p>
          <a class="btn btn-primary mt-5" routerLink="/studio" i18n>Publish an artifact</a>
        </div>
      } @else {
        <div #list class="tiles">
          @for (work of works.items(); track work.id) {
            <app-catalog-tile [work]="work" />
          }
        </div>
        <app-load-more [list]="works" [within]="list" label="Load more artifacts" i18n-label />
      }
    </section>
  `,
  imports: [
    DailyChallengePanel,
    LoadErrorComponent,
    LoadMore,
    RouterLink,
    CoverComponent,
    FeaturedTitles,
    CatalogTile,
    Icon,
    JamBanner,
    LabelButtons,
    LabelSelects,
    Shelf,
    TeamWorks,
    TitleTile,
  ],
})
export class WorksPage {
  private readonly http = inject(HttpClient);
  private readonly announcer = inject(Announcer);
  protected readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  protected readonly categoryName = categoryName;
  protected readonly categories = computed(() => {
    const selected = this.filter().category;
    return selected && !CATEGORIES.includes(selected) ? [...CATEGORIES, selected] : CATEGORIES;
  });
  protected readonly maxQuery = MAX_QUERY;
  private readonly labels = inject(Instance).labels;
  protected readonly filter = signal(filterOf(this.route.snapshot.queryParamMap, this.labels));
  /** Whether titles with mature themes are listed too: this person's choice, so it stays out of the address. */
  protected readonly mature = signal(false);
  protected readonly filtersOpen = signal(false);
  /** What is typed in the search box. */
  protected readonly draft = signal(this.filter().q);
  protected readonly sorts = CATALOG_SORTS;
  protected readonly devices = DEVICE_FILTERS;
  protected readonly filtered = computed(() => {
    const { q, labels, device, category, following } = this.filter();
    return !!(q || labels.length || device || category || following);
  });
  protected readonly heading = computed(() => {
    const { q, labels, category, following } = this.filter();
    if (!this.filtered())
      return this.team() ? $localize`Public artifacts` : $localize`All artifacts`;
    return [
      $localize`Artifacts`,
      following && $localize`Following`,
      category && categoryName(category),
      ...this.labels.named(labels).map((label) => label.name),
      q && `“${q}”`,
    ]
      .filter(Boolean)
      .join(', ');
  });
  protected readonly emptyTitle = computed(() =>
    this.filter().q
      ? $localize`No artifacts match “${this.filter().q}:q:”`
      : this.filter().following
        ? $localize`Nothing here from anyone you follow.`
        : $localize`No artifacts match`
  );
  private searchTimer: ReturnType<typeof setTimeout> | undefined;
  private readonly workspaces = inject(WorkspaceService);
  protected readonly team = this.workspaces.team;
  private readonly params = computed(() =>
    Object.fromEntries(
      Object.entries(paramsOf(this.filter())).filter(
        (entry): entry is [string, string | readonly string[]] => !!entry[1]
      )
    )
  );
  protected readonly works = pagedList<WorkView>({
    fetch: (cursor) => this.read('/api/works', cursor),
    noun: [$localize`artifact`, $localize`artifacts`],
  });
  /** The Team's own titles take the same search, but have their own order. */
  protected readonly teamQuery = computed(() => {
    const { sort: _, ...query } = this.params();
    return query;
  });
  /** The signed-in player's recently played works; empty for everyone else. */
  protected readonly play = (work: WorkView) => `${workPath(work)}/open`;
  protected readonly recent = signal<RecentWork[]>([]);
  private readonly recentLoads = signal(0);
  private readonly recentSettled = signal(true);
  private readonly featured = viewChild(FeaturedTitles);
  private readonly challenge = viewChild(DailyChallengePanel);
  private readonly jam = viewChild(JamBanner);
  private readonly late = signal(false);
  /** The list comes together with what stands above it, which would push it down later. */
  protected readonly settled = computed(
    () =>
      this.late() ||
      (this.recentSettled() &&
        [this.featured(), this.challenge(), this.jam()].every((part) => part?.settled() ?? true))
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.searchTimer));
    if (inject(PageHistory).returnsToForeign()) this.resetScope(true);
    onReturn(() => this.recentLoads.update((loads) => loads + 1));
    let user = this.auth.userId();
    let workspace = this.workspaces.current()?.id;
    effect(() => {
      const nextUser = this.auth.userId();
      const nextWorkspace = this.workspaces.current()?.id;
      if ((user && user !== nextUser) || (workspace && workspace !== nextWorkspace))
        untracked(() => this.resetScope());
      user = nextUser;
      workspace = nextWorkspace;
    });
    // Another link to this page, such as the one in the menu, changes only the address.
    this.route.queryParamMap.pipe(skip(1), takeUntilDestroyed()).subscribe((params) => {
      const filter = filterOf(params, this.labels);
      if (JSON.stringify(filter) === JSON.stringify(this.filter())) return;
      clearTimeout(this.searchTimer);
      this.filter.set(filter);
      this.draft.set(filter.q);
    });
    this.router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
      if (event instanceof NavigationStart && event.url.split(/[?#]/)[0] !== '/artifacts')
        clearTimeout(this.searchTimer);
    });
    effect(() => {
      this.params();
      this.mature();
      untracked(() => void this.list());
    });
    effect((onCleanup) => {
      if (this.works.loading()) return;
      const timer = setTimeout(() => this.late.set(true), ABOVE_MS);
      onCleanup(() => clearTimeout(timer));
    });
    let player: string | null = null;
    effect((onCleanup) => {
      const next = this.auth.isAuthenticated() ? this.auth.userId() : null;
      if (next !== player) {
        this.recent.set([]);
        this.recentSettled.set(!next);
      }
      player = next;
      // Again after a work, when what is shown stays until the answer.
      this.recentLoads();
      if (!player) return;
      const subscription = this.http
        .get<RecentWork[]>('/api/me/recent-works', inlineErrors())
        .pipe(finalize(() => this.recentSettled.set(true)))
        .subscribe({
          next: (recent) => this.recent.set(recent.slice(0, MAX_RECENT_SHOWN)),
          error: () => undefined,
        });
      onCleanup(() => subscription.unsubscribe());
    });
  }

  private resetScope(entering = false): void {
    clearTimeout(this.searchTimer);
    this.draft.set('');
    this.mature.set(false);
    if (!Object.keys(this.params()).length) return;
    this.filter.set(NO_FILTER);
    if (entering) {
      // Remove the previous team's filters after Back finishes activating this entry.
      queueMicrotask(() => {
        if (this.router.url.startsWith('/artifacts?'))
          void this.router.navigateByUrl('/artifacts', { replaceUrl: true });
      });
      return;
    }
    // During a switch the guard is already taking the user to the new workspace.
    const target = this.router.currentNavigation()?.extractedUrl.toString();
    if (!target || target.split(/[?#]/)[0] === '/artifacts') this.showFilters();
  }

  private listed = false;
  /** After a search or another filter, a screen reader is told that there is something else in the list. */
  private async list(): Promise<void> {
    const again = this.listed;
    this.listed = true;
    await this.works.load();
    const { length } = this.works.items();
    if (!again || !length || this.works.loading() || this.works.error()) return;
    this.announcer.announce(
      length === 1
        ? $localize`1 artifact shown`
        : $localize`${formatCount(length)}:count: artifacts shown`
    );
  }

  private read(url: string, cursor?: string): Promise<Page<WorkView>> {
    return firstValueFrom(
      this.http.get<Page<WorkView>>(url, {
        ...inlineErrors(),
        params: {
          ...this.params(),
          ...(this.mature() && { includeMature: 'true' }),
          ...(cursor && { cursor }),
        },
      })
    );
  }

  protected played(at: string): string {
    return $localize`Opened ${formatRelativeTime(at)}:ago:`;
  }

  /** Searches once typing pauses. */
  protected onSearch(value: string): void {
    this.draft.set(value);
    clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => this.searchNow(), SEARCH_DELAY_MS);
  }

  protected searchNow(): void {
    clearTimeout(this.searchTimer);
    const q = this.draft().trim().slice(0, MAX_QUERY);
    if (q !== this.filter().q) this.show({ q });
  }

  /** Shows the list with these changes to its filter. */
  protected show(change: Partial<CatalogFilter>): void {
    this.filter.update((filter) => ({ ...filter, ...change }));
    this.showFilters();
  }

  protected clearSearch(): void {
    clearTimeout(this.searchTimer);
    this.draft.set('');
    this.mature.set(false);
    this.show({ ...NO_FILTER, sort: this.filter().sort });
  }

  /** Puts the filter in the address. */
  private showFilters(): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: paramsOf(this.filter()),
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }
}
