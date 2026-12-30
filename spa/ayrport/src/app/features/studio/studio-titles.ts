import { Location } from '@angular/common';
import { httpResource } from '@angular/common/http';
import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  linkedSignal,
  untracked,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, type Params, Router, RouterLink } from '@angular/router';
import { errorMessage, inlineErrors } from '@jagveerllc/platform/http';
import { formatNumber } from '@jagveerllc/platform/i18n';
import { Announcer, LoadErrorComponent } from '@jagveerllc/platform/ui';
import type { Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { typedSearch, typingPause } from '@/shared/utils/typed-search';
import {
  type Audience,
  type StudioTitle,
  studioKind,
  studioPath,
  studioStatus,
} from './studio-game';
import { dollars } from './studio-sale';
import { StudioPager } from './studio-pager';

/** What the list can be narrowed to, by its name in the address and in the API. */
interface Filter {
  key: 'kind' | 'state' | 'audience';
  name: string;
  all: string;
  options: readonly { value: string; label: string }[];
}

/** One page of the list, and what it is a page of. */
interface Listing {
  items: readonly StudioTitle[];
  /** How many titles there are on all pages. */
  total: number;
  page: number;
  asked: Record<string, string>;
  workspace: string;
}

/** How many titles a page of the list has. */
const PAGE = 20;

/** Who can open a title, in a few words. */
const ACCESS: Record<Audience, string> = {
  Private: 'Only editors',
  People: 'People you invite',
  Team: 'Your team',
  Unlisted: 'Anyone with the link',
  Public: 'Everyone',
};

const same = (...values: string[]) => values.map((value) => ({ value, label: value }));

const capitalized = (text: string) => text[0].toUpperCase() + text.slice(1);

/** The workspace's titles, last changed first. The search, the filters and the page are in the address. */
@Component({
  selector: 'app-studio-titles',
  imports: [Icon, LoadErrorComponent, RouterLink, StudioPager],
  template: `
    <h2 class="section-title mb-5">Your titles</h2>
    @if (searchable()) {
      <form class="mb-5" role="search" (submit)="$event.preventDefault(); search(query.value)">
        <label class="find block">
          <span class="sr-only">Search your titles</span>
          <app-icon name="search" [weight]="2.2" />
          <input
            #query
            type="search"
            class="input"
            maxlength="100"
            placeholder="Title"
            [value]="typed()"
            (input)="type(query.value)"
          />
        </label>
        <div class="mt-2 grid grid-cols-[repeat(auto-fit,minmax(9.5rem,1fr))] gap-2">
          @for (filter of filters; track filter.key) {
            @if (filter.options.length > 1) {
              <label class="min-w-0" [class.max-sm:col-span-full]="filter.key === 'kind'">
                <span class="sr-only">{{ filter.name }}</span>
                <select
                  class="select w-full"
                  [attr.data-testid]="'filter-' + filter.key"
                  (change)="choose(filter, $any($event.target).value)"
                >
                  <option value="" [selected]="!asked()[filter.key]">{{ filter.all }}</option>
                  @for (option of filter.options; track option.value) {
                    <option
                      [value]="option.value"
                      [selected]="asked()[filter.key] === option.value"
                    >
                      {{ option.label }}
                    </option>
                  }
                </select>
              </label>
            }
          }
        </div>
      </form>
    }
    @if (error(); as error) {
      <app-load-error [message]="error" (retry)="reload()" />
    } @else if (!shown()) {
      <p class="text-fg-2" role="status">Loading titles…</p>
    } @else if (shown()?.total) {
      <div class="mb-3 flex flex-wrap items-center justify-between gap-x-4 gap-y-1">
        <p
          #count
          tabindex="-1"
          class="scroll-mt-24 text-sm text-fg-2 focus:outline-none"
          data-testid="titles-count"
        >
          {{ summary() }}
        </p>
        @if (pages() > 1) {
          <app-studio-pager
            #above
            label="Pages, above the titles"
            [page]="page()"
            [pages]="pages()"
          />
        }
      </div>
      <div class="grid gap-2" [attr.aria-busy]="list.isLoading()">
        @for (title of shown()?.items; track title.id) {
          @let status = statusOf(title);
          <article class="card" data-testid="studio-title">
            <div class="flex flex-wrap items-start justify-between gap-3">
              <h3 class="card-title">{{ title.title }}</h3>
              <span class="badge" [class]="status.look">{{ status.name }}</span>
            </div>
            <p class="mt-2 line-clamp-3 text-fg-2">
              {{ title.description || 'No description yet.' }}
            </p>
            <p class="mt-3 text-sm text-fg-3">
              {{ factsOf(title) }}
            </p>
            <a
              class="btn btn-secondary mt-4"
              [attr.data-title]="title.id"
              [routerLink]="path(workspace().slug, title)"
              (click)="leave(title.id)"
            >
              Manage {{ name(title.kind) }}
            </a>
            @if (
              instance.authoring &&
              !title.isPublished &&
              !title.isHidden &&
              (title.kind === 'story' || title.kind === 'poem')
            ) {
              <a
                class="btn btn-primary mt-4 ml-2 min-h-11"
                [routerLink]="
                  title.kind === 'story'
                    ? [...path(workspace().slug, title), 'write']
                    : path(workspace().slug, title)
                "
                [fragment]="title.kind === 'poem' ? 'work' : undefined"
                (click)="leave(title.id)"
                >Continue editing<span class="sr-only"> {{ title.title }}</span></a
              >
            }
          </article>
        }
      </div>
      @if (pages() > 1) {
        <app-studio-pager
          class="mt-4 flex justify-center"
          label="Pages, below the titles"
          [page]="page()"
          [pages]="pages()"
        />
      }
    } @else {
      <div class="card text-fg-2">
        @if (filtered()) {
          <p role="status">None of your titles match.</p>
          <button type="button" class="btn btn-secondary mt-4" (click)="clear()">
            Show all titles
          </button>
        } @else {
          <p>
            {{
              canCreate()
                ? 'Nothing here yet. Choose Create to start your first private draft.'
                : 'Nothing here yet.'
            }}
          </p>
        }
      </div>
    }
  `,
})
export class StudioTitles {
  readonly workspace = input.required<Workspace>();
  readonly canCreate = input(false);
  /** Whether there is anything to search through. */
  readonly searchable = input(true);

  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly instance = inject(Instance);
  private readonly location = inject(Location);
  private readonly injector = inject(Injector);
  private readonly announcer = inject(Announcer);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  protected readonly name = studioKind;
  protected readonly path = studioPath;
  protected readonly statusOf = studioStatus;

  /** The kind, and for whom it is and what it costs, or how far a draft is. */
  protected factsOf({
    kind,
    isPublished,
    audience,
    hasValidatedRelease,
    paid,
    price,
  }: StudioTitle) {
    return [
      capitalized(studioKind(kind)),
      isPublished
        ? ACCESS[audience]
        : hasValidatedRelease
          ? 'Ready to publish'
          : 'Nothing to publish yet',
      ...(paid && price ? [dollars(price)] : []),
    ].join(' · ');
  }

  /** A kind is a choice where there are several. */
  protected readonly filters: readonly Filter[] = [
    {
      key: 'kind',
      name: 'Type',
      all: 'All types',
      options: this.instance.kinds.map((kind) => ({
        value: kind,
        label: capitalized(studioKind(kind)),
      })),
    },
    {
      key: 'state',
      name: 'Status',
      all: 'Any status',
      options: same('Draft', 'Published', 'Offline', 'Hidden'),
    },
    {
      key: 'audience',
      name: 'Access',
      all: 'Any access',
      options: (Object.keys(ACCESS) as Audience[]).map((value) => ({
        value,
        label: ACCESS[value],
      })),
    },
  ];

  private readonly box = viewChild<ElementRef<HTMLInputElement>>('query');
  private readonly params = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  /** What the address asks for, in the API's words. */
  protected readonly asked = computed(
    () => {
      const asked: Record<string, string> = {};
      const q = this.params().get('q')?.trim().slice(0, 100);
      if (q) asked['q'] = q;
      for (const { key, options } of this.filters) {
        const value = this.params().get(key);
        if (options.some((option) => option.value === value)) asked[key] = value!;
      }
      return asked;
    },
    { equal: (a, b) => JSON.stringify(a) === JSON.stringify(b) }
  );
  protected readonly page = computed(() => {
    const page = this.params().get('page') ?? '';
    return /^[1-9]\d{0,4}$/.test(page) ? Number(page) : 1;
  });
  protected readonly filtered = computed(() => Object.keys(this.asked()).length > 0);
  protected readonly typed = typedSearch(() => this.asked()['q'] ?? '');
  private readonly pause = typingPause();

  private readonly workspaceId = computed(() => this.workspace().id);
  protected readonly list = httpResource<Pick<Listing, 'items' | 'total'>>(() => ({
    url: `/api/workspaces/${encodeURIComponent(this.workspaceId())}/games`,
    params: { ...this.asked(), page: this.page(), limit: PAGE },
    ...inlineErrors(),
  }));
  protected readonly error = computed(() => {
    const error = this.list.error();
    return error && errorMessage(error);
  });
  /** What is on the page stays until the next answer is there, unless it is another workspace's. */
  protected readonly shown = linkedSignal<Listing | undefined, Listing | undefined>({
    source: () =>
      this.list.hasValue()
        ? {
            ...this.list.value(),
            page: this.page(),
            asked: this.asked(),
            workspace: this.workspaceId(),
          }
        : undefined,
    computation: (answer, before) =>
      answer ?? (before?.value?.workspace === this.workspaceId() ? before.value : undefined),
  });
  protected readonly pages = computed(() => Math.ceil((this.shown()?.total ?? 0) / PAGE));
  protected readonly summary = computed(() => {
    const { items, total, page } = this.shown()!;
    const titles = `${formatNumber(total)} ${total === 1 ? 'title' : 'titles'}`;
    const first = (page - 1) * PAGE + 1;
    return this.pages() > 1 && items.length
      ? `${formatNumber(first)}–${formatNumber(first + items.length - 1)} of ${titles}`
      : titles;
  });
  private readonly count = viewChild<ElementRef<HTMLElement>>('count');
  private readonly above = viewChild('above', { read: ElementRef<HTMLElement> });
  /** The title that somebody opened from here. The list's entry in the browser's history has it, for the way back. */
  private opened = (this.location.getState() as { studioTitle?: string } | null)?.studioTitle;

  constructor() {
    let before: Listing | undefined;
    effect(() => {
      const now = this.shown();
      if (!now || now === before) return;
      // The last page went, or the address was typed.
      if (now.total && !now.items.length) return untracked(() => this.show({ page: this.pages() }));
      const turned = before?.asked === now.asked && before.page !== now.page;
      before = now;
      untracked(() => {
        const { opened } = this;
        this.opened = undefined;
        if (opened) this.afterRender(() => this.returnTo(opened));
        else if (turned) this.afterRender(() => this.arrive());
      });
    });
  }

  /** Reads the page again. */
  reload(): void {
    this.list.reload();
  }

  protected leave(title: string): void {
    this.location.replaceState(this.location.path(true), '', {
      ...(this.location.getState() as object | null),
      studioTitle: title,
    });
  }

  private returnTo(title: string): void {
    const links = this.host.querySelectorAll<HTMLElement>('[data-title]');
    const link = [...links].find(({ dataset }) => dataset['title'] === title);
    link?.scrollIntoView({ block: 'center', behavior: 'instant' });
    link?.focus({ preventScroll: true });
  }

  /** On another page. Who turned it above the list can go on turning. Everybody else starts at the top. */
  private arrive(): void {
    if (this.above()?.nativeElement.contains(document.activeElement)) {
      this.announcer.announce(`Page ${this.page()} of ${this.pages()}`);
      return;
    }
    const count = this.count()?.nativeElement;
    count?.scrollIntoView({ block: 'nearest', behavior: 'instant' });
    count?.focus({ preventScroll: true });
  }

  private afterRender(run: () => void): void {
    afterNextRender(run, { injector: this.injector });
  }

  /** Searches once typing pauses. */
  protected type(q: string): void {
    this.typed.set(q);
    this.pause.then(() => this.search(q));
  }

  protected search(q: string): void {
    this.narrow({ q: q.trim() || null });
  }

  protected choose({ key }: Filter, value: string): void {
    this.narrow({ [key]: value || null });
  }

  /** Shows the first page of the list with these changes to what the address asks for. */
  private narrow(change: Partial<Record<Filter['key'] | 'q', string | null>>): void {
    this.pause.cancel();
    this.show({ q: this.typed().trim() || null, ...change, page: null });
  }

  private show(queryParams: Params): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      replaceUrl: true,
      queryParamsHandling: 'merge',
      queryParams,
    });
  }

  /** The button goes with the empty list, so the search box takes the focus. */
  protected clear(): void {
    this.typed.set('');
    this.narrow({ kind: null, state: null, audience: null });
    this.box()?.nativeElement.focus();
  }
}
