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
import { toSignal } from '@angular/core/rxjs-interop';
import {
  ActivatedRoute,
  type ParamMap,
  Router,
  RouterLink,
  convertToParamMap,
} from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { inlineErrors } from '@jagveerllc/platform/http';
import { AuthService } from '@jagveerllc/platform/auth';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import type { PublicationKind } from '@/api/types';
import { AutosaveStore } from '@/core/autosave-store';
import { Instance } from '@/core/instance';
import { onReturn } from '@/core/page-history';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import type { Labels } from '@/core/labels';
import { LabelButtons, LabelSelects } from '@/shared/components/label-filters';
import { Icon } from '@/shared/components/icon';
import { priceLine } from '@/shared/titles/buy';
import { SaveRound } from '@/shared/titles/save-round';
import { Shelf } from '@/shared/titles/shelf';
import { TitleName } from '@/shared/titles/title-name';
import { TitleTile } from '@/shared/titles/title-tile';
import { type GameCard, makerName, needsNotice } from '../games/game-card';
import { DailyChallengePanel } from '../explore/daily-challenge';
import { JamBanner } from '../jams/jam-banner';
import { TeamWorks, teamWorksUrl } from '../works/team-works';
import { WorkTile } from '../works/work-tile';
import { media } from '@/core/kinds';
import { type Card } from '../works/works';
import { CoverComponent } from './cover';
import { isStory, languageName, verbFor } from './story';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { formatDuration } from '@/shared/utils/duration';
import { typedSearch, typingPause } from '@/shared/utils/typed-search';

/** What a list shows, as its address and the API's requests say it. */
interface Filters {
  q?: string;
  label?: readonly string[];
  language?: string;
  length?: 'short' | 'medium' | 'long';
  narrated?: 'true' | 'false';
}

/** What an address asks for. Home takes only a search, and has no labels. */
export function storyFilters(params: ParamMap, labels: Labels | null): Filters {
  const one = <T extends string>(key: string, options: readonly T[]) =>
    options.find((option) => option === params.get(key));
  const q = (params.get('q') ?? '').trim().slice(0, 100);
  const filters: Filters = q ? { q } : {};
  if (!labels) return filters;
  const label = labels.chosen(params.getAll('label'));
  if (label.length) filters.label = label;
  const language = params.get('language')?.trim();
  if (language && /^[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8})*$/.test(language) && language.length <= 35)
    filters.language = language;
  const length = one('length', ['short', 'medium', 'long']);
  if (length) filters.length = length;
  const narrated = one('narrated', ['true', 'false']);
  if (narrated) filters.narrated = narrated;
  return filters;
}

export function storyRequest(filters: Filters, mature: boolean): Params {
  const { length, ...rest } = filters;
  const params: Params = { ...rest };
  if (length === 'short') params['maxMinutes'] = '5';
  if (length === 'medium') {
    params['minMinutes'] = '6';
    params['maxMinutes'] = '15';
  }
  if (length === 'long') params['minMinutes'] = '16';
  if (mature) params['includeMature'] = 'true';
  return { ...params, sort: 'new' };
}

type Params = Record<string, string | readonly string[]>;

const NO_PAGE: Page<GameCard> = { items: [] };

/** Home asks this many of the person's teams for their newest titles. */
const TEAMS = 5;

/** The titles in a row of Home. */
const ROW = 6;

/** The order of Home's rows. */
const ORDER: readonly PublicationKind[] = ['game', 'track', 'story', 'image', 'poem'];

const FAILED: Partial<Record<PublicationKind, string>> = {
  poem: $localize`Could not load poems.`,
  image: $localize`Could not load graphics.`,
  track: $localize`Could not load music.`,
};

/** Another title each day, of those with a picture to show. */
function pick(cards: readonly GameCard[], day: number): GameCard | undefined {
  const pool = cards.filter((c) => c.media?.gallery?.length && !needsNotice(c));
  return pool[day % pool.length];
}

@Component({
  selector: 'app-discovery',
  imports: [
    DailyChallengePanel,
    JamBanner,
    LoadErrorComponent,
    LoadMore,
    RouterLink,
    CoverComponent,
    Icon,
    LabelButtons,
    LabelSelects,
    SaveRound,
    Shelf,
    TeamWorks,
    TitleName,
    TitleTile,
    WorkTile,
  ],
  templateUrl: './discovery.page.html',
  styleUrl: './discovery.page.css',
})
export class DiscoveryPage {
  private readonly auth = inject(AuthService);
  private readonly workspaces = inject(WorkspaceService);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly instance = inject(Instance);
  protected readonly catalog = this.route.snapshot.data['catalog'] === true;
  private readonly params = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  protected readonly storyLabels = this.instance.labels('story');
  private readonly gameLabels = this.instance.labels('game');
  protected readonly filters = computed(() =>
    storyFilters(this.params(), this.catalog ? this.storyLabels : null)
  );
  protected readonly labels = computed(() => this.filters().label ?? []);
  protected readonly q = computed(() => this.filters().q ?? '');
  protected readonly typed = typedSearch(this.q);
  private readonly query = (): Params => (this.q() ? { q: this.q() } : {});
  protected readonly browsing = computed(() => !this.catalog && !this.q());
  protected readonly filtered = computed(() => Object.keys(this.filters()).length > 0);
  protected readonly languages = 'en es fr pt de zh ja hi ar ko it'.split(' ');
  protected readonly languageOptions = computed(() => {
    const written = this.stories.items().map((card) => card.work?.language);
    const all = new Set([...this.languages, ...written, this.filters().language]);
    return [...all].filter((code) => !!code).map((code) => [code!, languageName(code!)]);
  });
  protected readonly filtersOpen = signal(
    this.catalog && Object.keys(this.filters()).some((k) => k !== 'q')
  );
  protected readonly mature = signal(false);
  protected readonly games = pagedList<GameCard>({
    fetch: (cursor) => this.read('/api/games', this.query(), cursor),
    noun: [$localize`game`, $localize`games`],
  });
  protected readonly stories = pagedList<GameCard>({
    fetch: (cursor) => this.readStories(this.filters(), this.catalog && this.mature(), cursor),
    noun: [$localize`story`, $localize`stories`],
  });
  /** The kinds beside games and stories that this instance lists, on Home and in its search. */
  protected readonly others = (this.catalog ? [] : media)
    .filter(({ kind }) => kind !== 'game' && kind !== 'story' && this.instance.lists(kind))
    .map((medium) => ({
      medium,
      works: pagedList<Card>({
        fetch: (cursor) =>
          this.read<Card>('/api/works', { ...this.query(), kind: medium.kind }, cursor),
        noun: [$localize`work`, $localize`works`],
      }),
    }));
  private readonly progressPending = signal(false);
  protected readonly continuing = signal<GameCard[]>([]);
  /** The newest titles that the person's teams share with their members, which no public list has. */
  protected readonly fromTeams = signal<Card[]>([]);
  /** The search for the current Team's own stories. Null with a filter that only the public list has. */
  protected readonly teamQuery = computed(() => {
    const { length, narrated, ...query } = this.filters();
    return this.catalog && !length && !narrated ? query : null;
  });
  /** The games and stories that operators chose for Home. Null until they are read. */
  private readonly chosen = signal<{
    games: readonly GameCard[];
    stories: readonly GameCard[];
  } | null>(null);
  protected readonly pending = computed(
    () =>
      this.stories.loading() ||
      (!this.catalog && this.games.loading()) ||
      this.others.some(({ works }) => works.loading()) ||
      (this.browsing() && !this.chosen())
  );
  protected readonly verb = verbFor;
  protected readonly priceLine = priceLine;
  private readonly time = (minutes: number) => formatDuration(minutes, 'minute', 'short');
  protected readonly placeholder = this.catalog
    ? $localize`Title or author`
    : this.instance.mixedCatalog
      ? $localize`Search all titles`
      : $localize`Search games and stories`;
  protected readonly makerName = makerName;
  /** What stands above a featured title. */
  protected readonly featured = (card: GameCard): string =>
    card.kind !== 'story'
      ? $localize`Featured game`
      : card.work?.narrated
        ? $localize`Featured story, narrated`
        : $localize`Featured story`;
  /** What stands under a title on a shelf. */
  protected readonly lineOf = (card: GameCard | Card): string => {
    if ('requiresAcknowledgement' in card && needsNotice(card)) return $localize`Mature themes`;
    const label = this.instance.labels(card.kind).brief(card.labels);
    if (card.kind === 'story' && 'work' in card && card.work)
      return [label, this.time(card.work.minutes)].filter(Boolean).join(', ');
    return label || card.contentNotes || '';
  };
  private readonly day = Math.floor(Date.now() / 86400000);
  /** One of the chosen games and stories, or of the newest where none is chosen. */
  protected readonly picks = computed(() => {
    const { games, stories } = this.chosen() ?? { games: [], stories: [] };
    return [
      pick(games, this.day) ?? pick(this.games.items(), this.day),
      pick(stories, this.day) ?? pick(this.stories.items(), this.day),
    ].filter((c) => !!c);
  });
  private readonly tile = (card: GameCard) => ({
    card,
    id: card.id,
    name: card.title,
    line: this.lineOf(card),
    link: [card.kind === 'story' ? '/stories' : '/games', card.id],
  });
  /** What the page lists: one row of each kind on Home, everything that a search finds, or the stories. */
  protected readonly shelves = computed(() => {
    const picks = new Set(this.browsing() ? this.picks().map((c) => c.id) : []);
    const row = <T extends { id: string }>(cards: T[]) =>
      this.browsing() ? cards.filter((card) => !picks.has(card.id)).slice(0, ROW) : cards;
    const shelf = (
      kind: PublicationKind,
      list: { error: () => string | null },
      failed: string,
      cards: { games?: GameCard[]; works?: Card[] }
    ) => ({
      kind,
      name: media.find((medium) => medium.kind === kind)!.label,
      path: media.find((medium) => medium.kind === kind)!.path,
      error: list.error() && failed,
      tiles: row(cards.games ?? []).map(this.tile),
      works: row(cards.works ?? []),
    });
    const stories = shelf('story', this.stories, $localize`Could not load stories.`, {
      games: this.stories.items(),
    });
    if (this.catalog) return [stories];
    const games = shelf('game', this.games, $localize`Could not load games.`, {
      games: this.games.items(),
    });
    const others = this.others.map(({ medium, works }) =>
      shelf(medium.kind, works, FAILED[medium.kind] ?? '', { works: works.items() })
    );
    return [games, stories, ...others].sort(
      (a, b) => ORDER.indexOf(a.kind) - ORDER.indexOf(b.kind)
    );
  });
  protected readonly nothing = computed(
    () =>
      !this.catalog &&
      this.shelves().every(({ error, tiles, works }) => !error && !tiles.length && !works.length) &&
      !this.picks().length
  );

  protected storiesOf(count: number, more: boolean): string {
    return count === 1 && !more
      ? $localize`1 story`
      : $localize`${formatNumber(count) + (more ? '+' : '')}:count: stories`;
  }

  /** Changes with every new load, so that an answer about an older one is dropped. */
  private epoch = 0;
  private readonly pause = typingPause();

  constructor() {
    inject(DestroyRef).onDestroy(() => this.epoch++);
    onReturn(() => {
      if (this.browsing()) void this.loadProgress(this.epoch);
    });
    let lastUser = this.auth.userId();
    effect(() => {
      const account = this.auth.userId();
      if (lastUser !== account) {
        this.mature.set(false);
        lastUser = account;
      }
      this.auth.isAuthenticated();
      this.filters();
      this.mature();
      if (!this.auth.loading()) untracked(() => void this.load());
    });
    effect((onCleanup) => {
      const teams = this.browsing()
        ? this.workspaces.workspaces().filter((w) => w.kind === 'Team')
        : [];
      let current = true;
      onCleanup(() => (current = false));
      untracked(() => this.fromTeams.set([]));
      if (teams.length)
        void this.teamWorks(teams.slice(0, TEAMS).map((team) => team.id)).then((works) => {
          if (current) this.fromTeams.set(works);
        });
    });
  }
  /** Both lists from the top, then on Home what the person was in the middle of. */
  private async load() {
    const epoch = ++this.epoch;
    const shelf = this.browsing();
    this.continuing.set([]);
    this.progressPending.set(shelf);
    await Promise.all([
      this.stories.load(),
      this.catalog || this.games.load(),
      ...this.others.map(({ works }) => works.load()),
      shelf && this.loadChosen(),
    ]);
    if (shelf && epoch === this.epoch) await this.loadProgress(epoch);
  }
  /** Again after something was played, when what is shown stays until the answer. */
  private async loadProgress(epoch: number) {
    try {
      if (!this.auth.isAuthenticated()) await this.deviceHistory(epoch);
      else {
        const cards = await firstValueFrom(
          this.http.get<GameCard[]>('/api/continue', inlineErrors())
        );
        if (epoch === this.epoch)
          this.continuing.set(cards.filter((c) => c.suitability !== 'mature').slice(0, 4));
      }
    } catch {
      /* The rest of Home does without it. */
    } finally {
      if (epoch === this.epoch) this.progressPending.set(false);
    }
  }
  private async loadChosen(): Promise<void> {
    if (this.chosen()) return;
    const params = { featured: 'true', sort: 'new' };
    const [games, stories] = await Promise.all([
      this.read('/api/games', params).catch(() => NO_PAGE),
      this.read('/api/stories', params).catch(() => NO_PAGE),
    ]);
    this.chosen.set({ games: games.items, stories: stories.items.filter(isStory) });
  }
  /** Again, after a failure. */
  protected reload(): void {
    void this.load();
  }
  private read<T = GameCard>(url: string, params: Params, cursor?: string | null) {
    return firstValueFrom(
      this.http.get<Page<T>>(url, {
        ...inlineErrors(),
        params: { ...params, ...(cursor && { cursor }) },
      })
    );
  }
  private async readStories(
    filters: Filters,
    mature: boolean,
    cursor?: string | null
  ): Promise<Page<GameCard>> {
    const page = await this.read('/api/stories', storyRequest(filters, mature), cursor);
    return {
      ...page,
      items: page.items.filter((c) => isStory(c) && (mature || c.suitability !== 'mature')),
    };
  }
  private async teamWorks(teams: string[]): Promise<Card[]> {
    const pages = await Promise.all(
      teams.map((id) =>
        this.read<Card>(teamWorksUrl(id), {}).catch((): Page<Card> => ({ items: [] }))
      )
    );
    return pages
      .flatMap((page) => page.items)
      .sort((a, b) => (b.publishedAt ?? '').localeCompare(a.publishedAt ?? ''))
      .slice(0, 4);
  }
  private async deviceHistory(epoch: number) {
    // Page through ordinary public listings only. Never disclose the device's saved IDs,
    // timestamps or choices to look up missing cards. A withdrawn title may never match.
    let games = this.pageOf(this.games);
    let stories = this.pageOf(this.stories);
    const cards = new Map<string, GameCard>();
    const matches: { card: GameCard; updatedAt: string }[] = [];
    try {
      const count = await AutosaveStore.deviceCount(window.indexedDB);
      if (!count || epoch !== this.epoch) return;
      // Bound the guest shelf to three pages per catalog, including the Home page.
      for (let page = 1; page <= 3; page++) {
        const ids: string[] = [];
        for (const card of [...games.items, ...stories.items]) {
          if (cards.has(card.id) || card.suitability === 'mature') continue;
          ids.push(card.id);
          cards.set(card.id, card);
        }
        const times = await AutosaveStore.deviceHistory(window.indexedDB, ids);
        if (epoch !== this.epoch) return;
        for (const { id, updatedAt } of times) matches.push({ card: cards.get(id)!, updatedAt });
        matches.sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
        this.continuing.set(matches.slice(0, 4).map((item) => item.card));
        if (page === 3 || matches.length >= count || !(games.nextCursor || stories.nextCursor))
          return;
        const next = (page: Page<GameCard>, read: (cursor: string) => Promise<Page<GameCard>>) =>
          page.nextCursor ? read(page.nextCursor).catch(() => NO_PAGE) : NO_PAGE;
        [games, stories] = await Promise.all([
          next(games, (cursor) => this.read('/api/games', {}, cursor)),
          next(stories, (cursor) => this.readStories({}, false, cursor)),
        ]);
        if (epoch !== this.epoch) return;
      }
    } catch {
      /* Optional local storage. */
    }
  }
  private pageOf(list: typeof this.games): Page<GameCard> {
    return { items: list.items(), nextCursor: list.cursor() };
  }
  protected find(value: string, instant = false) {
    this.typed.set(value);
    if (instant) this.filter({ q: value });
    else this.pause.then(() => this.filter({ q: value }));
  }
  /** Shows the list with these changes to what it filters by. */
  protected filter(change: Partial<Record<keyof Filters, string | readonly string[]>>) {
    this.pause.cancel();
    const wanted = { ...this.filters(), q: this.typed(), ...change };
    void this.router.navigate([], {
      relativeTo: this.route,
      replaceUrl: true,
      queryParams: storyFilters(convertToParamMap(wanted), this.catalog ? this.storyLabels : null),
    });
  }
  protected clear() {
    this.pause.cancel();
    this.mature.set(false);
    this.typed.set('');
    this.filtersOpen.set(false);
    void this.router.navigate([], { relativeTo: this.route, replaceUrl: true, queryParams: {} });
  }
}
