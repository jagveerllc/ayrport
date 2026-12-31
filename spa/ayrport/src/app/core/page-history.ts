import { Location } from '@angular/common';
import {
  DOCUMENT,
  Directive,
  Injectable,
  Injector,
  type Signal,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  ActivatedRoute,
  type ActivatedRouteSnapshot,
  type DetachedRouteHandle,
  NavigationCancel,
  NavigationCancellationCode,
  NavigationEnd,
  NavigationStart,
  type Params,
  type Route,
  Router,
  UrlTree,
  destroyDetachedRouteHandle,
} from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { PLATFORM_CONFIG } from '@jagveerllc/platform/config';
import { PageTitle, WorkspaceReuse } from '@jagveerllc/platform/shell';
import { Subject, filter } from 'rxjs';
import { LastSaves } from '@/core/last-saves';
import { WorkspaceService } from '@/core/workspaces/workspace.service';

/**
 * What a page is on the way to a title and back, as its route's data says. A `list` and a `title` page stay as they
 * were left, for the way back. A `play` page never does, nor one to edit something, and a link back from it takes it out
 * of the history.
 */
export type VisitKind = 'list' | 'title' | 'play';

/**
 * The page above one that runs works, as its route's data says under `above`. A work can go back in the tab's history in
 * some browsers. It gets no further than this page when the person came from elsewhere.
 */
export type PageAbove = (url: string) => string;

/** One entry of the browser's history that this app made. */
interface Visit {
  /** The navigation that made it. */
  id: number;
  url: string;
  kind?: VisitKind;
  /** From another account or workspace: nothing of it may show again. */
  foreign?: boolean;
  page?: { handle: DetachedRouteHandle; route: Route };
  place?: { name: string; scroll: number; focus: Element | null; shelves: [Element, number][] };
}

/** How many pages stay in memory. */
const MAX_PAGES = 10;

/** Where the router keeps the place of an entry among its own, which it needs to undo a step back. */
const ENTRY = 'ɵrouterPageId';

const kindOf = (route: ActivatedRouteSnapshot | null): VisitKind | undefined =>
  route?.routeConfig?.data?.['visit'];

function destroy(visit: Visit): void {
  if (visit.page) destroyDetachedRouteHandle(visit.page.handle);
  visit.page = undefined;
}

/** The pages that the person comes back to, once what they just played is saved. */
@Injectable({ providedIn: 'root' })
class Returns extends Subject<ActivatedRoute> {}

/**
 * Runs whenever the person comes back to the page as they left it. It is for what a play changes, such as a bookmark: the
 * page shows it in place, without loading again. Call it while the page, or a part of it, is created.
 */
export function onReturn(run: () => void): void {
  const page = inject(ActivatedRoute, { optional: true });
  inject(Returns)
    .pipe(
      filter((route) => route === page),
      takeUntilDestroyed()
    )
    .subscribe(run);
}

/**
 * Whether the page is the one that shows. It isn't while it stays in memory for the way back, where its own effects
 * don't run. Call it while the page is created.
 */
export function onScreen(): Signal<boolean> {
  const page = inject(ActivatedRoute, { optional: true });
  const router = inject(Router);
  const shown = signal(true);
  router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
    if (!(event instanceof NavigationEnd)) return;
    let route: ActivatedRoute | null = router.routerState.root;
    while (route && route !== page) route = route.firstChild;
    shown.set(!!route);
  });
  return shown.asReadonly();
}

/**
 * Where the person has been, and the pages that they come back to: the browser's Back and the pages' own back links
 * show a list or a title's page as it was, at once, without loading it again.
 */
@Injectable({ providedIn: 'root' })
export class PageHistory {
  private readonly document = inject(DOCUMENT);
  private readonly location = inject(Location);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly workspaces = inject(WorkspaceService);
  private readonly title = inject(PageTitle);
  private readonly lastSaves = inject(LastSaves);
  private readonly app = inject(PLATFORM_CONFIG).app.name;
  private readonly trail = signal<readonly Visit[]>([]);
  private readonly at = signal(-1);
  private readonly current = computed<Visit | undefined>(() => this.trail()[this.at()]);
  /** Where Back or Forward is going: an index of the trail, or -1 for an entry from before it. */
  private target?: number;
  private redirected = false;
  private attached = false;
  private readonly returns = inject(Returns);

  /** The list that the current title was opened from, however many titles ago. */
  readonly list = computed(() => {
    for (let i = this.at() - 1; i >= 0; i--) {
      const { kind, url, foreign } = this.trail()[i];
      if (kind === 'list') return foreign ? undefined : url;
      if (kind !== 'title' && kind !== 'play') return undefined;
    }
    return undefined;
  });

  /** The page of this path that the current one was opened from, with the search and filters it had. */
  openedFrom(path: string): string | undefined {
    const visit = this.trail()[this.at() - 1];
    return visit && !visit.foreign && visit.url.split('?')[0] === path ? visit.url : undefined;
  }

  constructor() {
    this.router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
      if (event instanceof NavigationStart) this.leave(event);
      else if (event instanceof NavigationEnd) this.arrive(event);
      else if (event instanceof NavigationCancel)
        this.redirected = event.code === NavigationCancellationCode.Redirect;
    });

    let user: string | null | undefined;
    let workspace: string | undefined;
    effect(() => {
      if (this.auth.loading()) return;
      const nextUser = this.auth.userId();
      const nextWorkspace = this.workspaces.current()?.id;
      if (
        (user !== undefined && user !== nextUser) ||
        (workspace && nextWorkspace && workspace !== nextWorkspace)
      )
        untracked(() => this.forget());
      user = nextUser;
      workspace = nextWorkspace;
    });
  }

  /** Whether this navigation goes back to a page of another account or workspace. */
  returnsToForeign(): boolean {
    return !!this.destination()?.foreign;
  }

  /** Back to this address where the person came from it, else forward to it. */
  back(url: string): void {
    const navigate = () =>
      void this.router.navigateByUrl(url, { replaceUrl: this.current()?.kind === 'play' });
    const steps = this.stepsTo(url);
    if (!steps) return navigate();
    const from = this.router.lastSuccessfulNavigation()?.id;
    this.location.historyGo(-steps);
    // A work can add entries of its own to the browser's history. Going back then changes only the work.
    setTimeout(() => {
      if (!this.router.currentNavigation() && this.router.lastSuccessfulNavigation()?.id === from)
        navigate();
    }, 300);
  }

  /** The kept page for this route, when the person is on the way back to it. */
  kept(route: ActivatedRouteSnapshot): DetachedRouteHandle | null {
    const page = this.destination()?.page;
    return page && page.route === route.routeConfig ? page.handle : null;
  }

  /** Whether the page of this route, which is being left, stays. */
  keeps(route: ActivatedRouteSnapshot): boolean {
    const kind = kindOf(route);
    const visit = this.current();
    return (
      (kind === 'list' || kind === 'title') &&
      !!visit?.place &&
      !visit.foreign &&
      // A page about one thing has its name once it has loaded. Until then there is nothing to keep.
      (!route.paramMap.keys.length || visit.place.name !== route.title) &&
      // Its entry goes from the history: nothing leads back to it.
      (this.target !== undefined || !this.router.currentNavigation()?.extras.replaceUrl) &&
      // An open dialog holds the rest of the window. It ends with its page.
      !this.document.querySelector('#main-content [role="dialog"]')
    );
  }

  /** Keeps the page that is left, or with null lets go of the one that is shown again. */
  store(route: ActivatedRouteSnapshot, handle: DetachedRouteHandle | null): void {
    const visit = handle ? this.current() : this.destination();
    if (!visit) return;
    if (handle) {
      destroy(visit);
      visit.page = { handle, route: route.routeConfig! };
    } else {
      visit.page = undefined;
      this.attached = true;
    }
  }

  /** Lets go of every page, as when the frame around them goes. */
  clear(): void {
    this.trail().forEach(destroy);
  }

  private destination(): Visit | undefined {
    return this.target === undefined ? undefined : this.trail()[this.target];
  }

  private stepsTo(url: string): number {
    for (let i = this.at() - 1; i >= 0; i--) {
      const visit = this.trail()[i];
      if (visit.url === url && !visit.foreign) return this.at() - i;
      if (visit.kind !== 'title' && visit.kind !== 'play') return 0;
    }
    return 0;
  }

  private leave(event: NavigationStart): void {
    if (event.navigationTrigger === 'popstate')
      this.target = this.trail().findIndex(({ id }) => id === event.restoredState?.navigationId);
    // A guard that sends Back elsewhere does so within the entry that Back went to.
    else if (!this.redirected) this.target = undefined;
    this.redirected = this.attached = false;

    const visit = this.current();
    const main = this.document.getElementById('main-content');
    if (!visit || !main || (visit.kind !== 'list' && visit.kind !== 'title')) return;
    const active = this.document.activeElement;
    const { title } = this.document;
    const app = ` · ${this.app}`;
    visit.place = {
      name: title.endsWith(app) ? title.slice(0, -app.length) : '',
      scroll: this.document.defaultView!.scrollY,
      focus: active !== main && main.contains(active) ? active : null,
      // The browser forgets how far a row was scrolled once it is out of the document.
      shelves: [...main.querySelectorAll('*')]
        .filter((element) => element.scrollLeft)
        .map((element) => [element, element.scrollLeft]),
    };
  }

  private arrive({ id, urlAfterRedirects: url }: NavigationEnd): void {
    const { extras } = this.router.lastSuccessfulNavigation()!;
    if (extras.skipLocationChange) return;
    const returned = this.attached ? this.destination() : undefined;
    let route = this.router.routerState.root;
    while (route.firstChild) route = route.firstChild;

    const visit: Visit = { id, url, kind: kindOf(route.snapshot) };
    const { trail, at } = this;
    const last = this.current();
    if (this.target === -1 || !last) {
      trail().forEach(destroy);
      trail.set([visit]);
      at.set(0);
    } else if (this.target !== undefined || extras.replaceUrl || last.url === url) {
      const index = this.target ?? at();
      visit.page = trail()[index].page;
      trail.update((visits) => visits.map((other, i) => (i === index ? visit : other)));
      at.set(index);
    } else {
      // What was ahead can't be reached any more.
      trail()
        .slice(at() + 1)
        .forEach(destroy);
      trail.update((visits) => [...visits.slice(0, at() + 1), visit]);
      at.update((index) => index + 1);
    }
    if (this.target === undefined && at() === 0) this.putAbove(visit, route.snapshot);
    this.target = undefined;
    trail()
      .filter((kept) => kept.page)
      .map((kept) => ({ kept, distance: Math.abs(trail().indexOf(kept) - at()) }))
      .sort((a, b) => a.distance - b.distance)
      .slice(MAX_PAGES)
      .forEach(({ kept }) => destroy(kept));

    if (!returned?.place) return;
    this.restore(returned.place);
    void this.lastSaves.settled().then(() => this.returns.next(route));
  }

  /** Gives the first page of the tab that is ours an entry before it, for the page above it. */
  private putAbove(visit: Visit, route: ActivatedRouteSnapshot): void {
    const above = route.data['above'] as PageAbove | undefined;
    const { history, navigator } = this.document.defaultView!;
    const state = (this.location.getState() ?? {}) as Record<string, unknown>;
    // Chromium keeps works out of the history by itself. After a reload the entry is there already.
    if (!above || history.length < 2 || 'userAgentData' in navigator) return;
    if (state['above'] || state[ENTRY]) return;
    const url = above(visit.url);
    this.location.replaceState(url, '', { navigationId: -1, [ENTRY]: -1 });
    this.location.go(visit.url, '', { ...state, above: true });
    this.trail.set([{ id: -1, url }, visit]);
    this.at.set(1);
  }

  /** Before the browser paints, so that nothing moves. */
  private restore({ name, scroll, focus, shelves }: NonNullable<Visit['place']>): void {
    this.title.set(name);
    for (const [shelf, left] of shelves) shelf.scrollLeft = left;
    this.document.defaultView!.scrollTo({ top: scroll, behavior: 'instant' });
    (focus as HTMLElement | null)?.focus({ preventScroll: true });
  }

  /** Nothing that another account or workspace saw may show again. */
  private forget(): void {
    this.clear();
    this.trail.update((visits) => visits.map((visit) => ({ ...visit, foreign: true })));
  }
}

/** Keeps and brings back pages as `PageHistory` says. The router needs this before there can be a history. */
@Injectable({ providedIn: 'root' })
export class KeptPages extends WorkspaceReuse {
  private readonly injector = inject(Injector);

  private get history(): PageHistory {
    return this.injector.get(PageHistory);
  }

  /** Another title is another page, so that the one before it can stay. */
  override shouldReuseRoute(
    next: ActivatedRouteSnapshot,
    current: ActivatedRouteSnapshot
  ): boolean {
    return (
      super.shouldReuseRoute(next, current) &&
      ((!kindOf(next) && !next.routeConfig?.data?.['project']) ||
        next.paramMap.keys.every((key) => next.params[key] === current.params[key]))
    );
  }

  override shouldDetach(route: ActivatedRouteSnapshot): boolean {
    return this.history.keeps(route);
  }

  override store(route: ActivatedRouteSnapshot, handle: DetachedRouteHandle | null): void {
    this.history.store(route, handle);
  }

  override shouldAttach(route: ActivatedRouteSnapshot): boolean {
    return !!this.history.kept(route);
  }

  override retrieve(route: ActivatedRouteSnapshot): DetachedRouteHandle | null {
    return this.history.kept(route);
  }
}

/** A link back. It takes the person to that page as they left it when they came from there. */
@Directive({
  selector: 'a[appBack]',
  host: { '[attr.href]': 'href()', '(click)': 'go($event)' },
})
export class BackLink {
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly history = inject(PageHistory);
  /** An address, or the commands that make one. */
  readonly appBack = input.required<string | readonly unknown[]>();
  readonly queryParams = input<Params>();
  private readonly url = computed(() => {
    const to = this.appBack();
    const tree: UrlTree =
      typeof to === 'string'
        ? this.router.parseUrl(to)
        : this.router.createUrlTree(to, { queryParams: this.queryParams() });
    return this.router.serializeUrl(tree);
  });
  protected readonly href = computed(() => this.location.prepareExternalUrl(this.url()));

  protected go(event: MouseEvent): void {
    if (event.button || event.ctrlKey || event.shiftKey || event.altKey || event.metaKey) return;
    event.preventDefault();
    this.history.back(this.url());
  }
}
