import { Location } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  untracked,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { inlineErrors } from '@jagveerllc/platform/http';
import { LoadMore, type Page, pagedList } from '@jagveerllc/platform/lists';
import { LoadErrorComponent } from '@jagveerllc/platform/ui';
import { firstValueFrom } from 'rxjs';
import type { Workspace } from '@/api/types';
import { Instance } from '@/core/instance';
import { Icon } from '@/shared/components/icon';
import { typedSearch, typingPause } from '@/shared/utils/typed-search';
import { type StudioTitle, isNative, studioKind, studioPath } from './studio-game';

/** What the list can be narrowed to, by its name in the address and in the API. */
interface Filter {
  key: 'kind' | 'state' | 'audience';
  name: string;
  all: string;
  options: readonly { value: string; label: string }[];
}

/** Where somebody left the list to open a title. The list's entry in the browser's history has it, for the way back. */
interface Place {
  pages: number;
  title: string;
}

/** How many titles a page of the list has. */
const PAGE = 20;

const same = (...values: string[]) => values.map((value) => ({ value, label: value }));

const capitalized = (text: string) => text[0].toUpperCase() + text.slice(1);

/** The workspace's titles, last changed first. The search and the filters are in the page's address. */
@Component({
  selector: 'app-studio-titles',
  imports: [Icon, LoadErrorComponent, LoadMore, RouterLink],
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
            placeholder="Title or slug"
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
    @if (titles.error(); as error) {
      <app-load-error [message]="error" (retry)="titles.load()" />
    } @else {
      <div #list class="grid gap-2" [attr.aria-busy]="titles.loading()">
        @for (title of titles.items(); track title.id) {
          <article class="card" data-testid="studio-title">
            <div class="flex flex-wrap items-start justify-between gap-3">
              <h3 class="card-title">{{ title.title }}</h3>
              <span class="badge">{{
                title.isHidden
                  ? 'Hidden'
                  : title.isPublished
                    ? 'Published'
                    : title.canReturn
                      ? 'Offline'
                      : 'Draft'
              }}</span>
            </div>
            <p class="mt-2 line-clamp-3 text-fg-2">
              {{ title.description || 'No description yet.' }}
            </p>
            <p class="mt-3 text-sm text-fg-3">
              {{ title.audience }} access ·
              {{ title.hasValidatedRelease ? '' : 'No ' }}
              {{ native(title.kind) ? 'edition' : 'build' }}
              {{ title.hasValidatedRelease ? 'ready' : 'yet' }}
            </p>
            <a
              class="btn btn-secondary mt-4"
              [attr.data-title]="title.id"
              [routerLink]="path(workspace().slug, title)"
              (click)="leave(title.id)"
            >
              Manage {{ name(title.kind) }}
            </a>
          </article>
        }
      </div>
      @if (titles.loading()) {
        @if (!titles.items().length) {
          <p class="text-fg-2" role="status">Loading titles…</p>
        }
      } @else if (!titles.items().length) {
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
                  ? 'Nothing here yet. Start your first draft in the form.'
                  : 'Nothing here yet.'
              }}
            </p>
          }
        </div>
      }
      <app-load-more [list]="titles" [within]="list" label="More titles" />
    }
  `,
})
export class StudioTitles {
  readonly workspace = input.required<Workspace>();
  readonly canCreate = input(false);
  /** Whether there is anything to search through. */
  readonly searchable = input(true);

  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly instance = inject(Instance);
  private readonly location = inject(Location);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  protected readonly name = studioKind;
  protected readonly native = isNative;
  protected readonly path = studioPath;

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
      options: same('Private', 'People', 'Team', 'Unlisted', 'Public'),
    },
  ];

  private readonly box = viewChild<ElementRef<HTMLInputElement>>('query');
  private readonly params = toSignal(this.route.queryParamMap, {
    initialValue: this.route.snapshot.queryParamMap,
  });
  /** What the address asks for, in the API's words. */
  protected readonly asked = computed(() => {
    const asked: Record<string, string> = {};
    const q = this.params().get('q')?.trim().slice(0, 100);
    if (q) asked['q'] = q;
    for (const { key, options } of this.filters) {
      const value = this.params().get(key);
      if (options.some((option) => option.value === value)) asked[key] = value!;
    }
    return asked;
  });
  protected readonly filtered = computed(() => Object.keys(this.asked()).length > 0);
  protected readonly typed = typedSearch(() => this.asked()['q'] ?? '');
  private readonly pause = typingPause();

  protected readonly titles = pagedList<StudioTitle>({
    fetch: (cursor) =>
      firstValueFrom(
        this.http.get<Page<StudioTitle>>(
          `/api/workspaces/${encodeURIComponent(this.workspace().id)}/games`,
          { ...inlineErrors(), params: { ...this.asked(), limit: PAGE, ...(cursor && { cursor }) } }
        )
      ),
    noun: ['title', 'titles'],
  });
  private readonly workspaceId = computed(() => this.workspace().id);
  /** The workspace whose titles are on the page. */
  private shown?: string;
  private place = (this.location.getState() as { studioTitles?: Place } | null)?.studioTitles;

  constructor() {
    const asked = computed(() => JSON.stringify(this.asked()));
    effect(() => {
      asked();
      this.workspaceId();
      untracked(() => this.reload());
    });
  }

  /** Reads the list again. What is on the page stays until the answer is there, unless it is another workspace's. */
  reload(): void {
    const workspace = this.workspaceId();
    const place = this.place;
    this.place = undefined;
    void this.titles
      .load({ keep: this.shown === workspace, pages: place?.pages })
      .then((loaded) => {
        if (loaded && place) this.returnTo(place.title);
      });
    this.shown = workspace;
  }

  protected leave(title: string): void {
    this.location.replaceState(this.location.path(true), '', {
      ...(this.location.getState() as object | null),
      studioTitles: { pages: this.titles.pages, title } satisfies Place,
    });
  }

  private returnTo(title: string): void {
    const show = () => {
      const links = this.host.querySelectorAll<HTMLElement>('[data-title]');
      const link = [...links].find(({ dataset }) => dataset['title'] === title);
      link?.scrollIntoView({ block: 'center', behavior: 'instant' });
      link?.focus({ preventScroll: true });
    };
    afterNextRender(show, { injector: this.injector });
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

  /** Shows the list with these changes to what the address asks for. */
  private narrow(change: Partial<Record<Filter['key'] | 'q', string | null>>): void {
    this.pause.cancel();
    void this.router.navigate([], {
      relativeTo: this.route,
      replaceUrl: true,
      queryParamsHandling: 'merge',
      queryParams: { q: this.typed().trim() || null, ...change },
    });
  }

  /** The button goes with the empty list, so the search box takes the focus. */
  protected clear(): void {
    this.typed.set('');
    this.narrow({ kind: null, state: null, audience: null });
    this.box()?.nativeElement.focus();
  }
}
