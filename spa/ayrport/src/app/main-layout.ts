import {
  Component,
  DOCUMENT,
  DestroyRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive } from '@angular/router';
import { AuthService } from '@jagveerllc/platform/auth';
import { PLATFORM_CONFIG } from '@jagveerllc/platform/config';
import { Notifications } from '@jagveerllc/platform/notifications';
import {
  AppShell,
  HomeScreen,
  type NavItem,
  type UserMenuItem,
  homeScreenLabel,
  shownPages,
} from '@jagveerllc/platform/shell';
import { Arrival } from '@/core/arrival';
import { fetchGameLibraries } from '@/core/game-libraries';
import { Instance } from '@/core/instance';
import { PageHistory } from '@/core/page-history';
import { WorkspaceService } from '@/core/workspaces/workspace.service';
import { ExploreWarmup } from '@/features/explore/explore-warmup';
import { PlayerDock } from '@/features/works/player';
import { Icon } from '@/shared/components/icon';
import { TabBar } from './tab-bar';

const MINE: UserMenuItem[] = [
  {
    label: $localize`Saved`,
    link: '/saved',
    icon: 'M17.593 3.322c1.1.128 1.907 1.077 1.907 2.185V21L12 17.25 4.5 21V5.507c0-1.108.806-2.057 1.907-2.185a48.507 48.507 0 0111.186 0z',
    testId: 'user-menu-saved',
  },
  {
    label: $localize`Shared with you`,
    link: '/shares',
    icon: 'M21.75 6.75v10.5a2.25 2.25 0 01-2.25 2.25h-15a2.25 2.25 0 01-2.25-2.25V6.75m19.5 0A2.25 2.25 0 0019.5 4.5h-15a2.25 2.25 0 00-2.25 2.25m19.5 0v.243a2.25 2.25 0 01-1.07 1.916l-7.5 4.615a2.25 2.25 0 01-2.36 0L3.32 8.91a2.25 2.25 0 01-1.07-1.916V6.75',
    testId: 'user-menu-shares',
  },
];

/** The pages whose workspace a person chooses in the bar. The catalog is the same in all of them, but for a row or two. */
const MANAGING = /^\/(?:w|studio|settings|connect)(?:[/?#]|$)/;

const EXPLORE = /^\/explore(?:[?#]|$)/;

/** The frame around every page. The catalog and the player are public, so visitors have its bars too. */
@Component({
  selector: 'app-main-layout',
  imports: [AppShell, Icon, PlayerDock, RouterLink, RouterLinkActive, TabBar],
  providers: [ExploreWarmup],
  template: `
    <app-shell
      [class.managing]="managing()"
      [nav]="nav()"
      homeLink="/"
      [userMenu]="mine"
      [quiet]="reading()"
    >
      <div appbarTools class="contents">
        <button
          type="button"
          class="btn btn-ghost btn-icon to-search"
          (click)="search()"
          data-testid="to-search"
        >
          <app-icon name="search" [size]="26" />
          <span class="sr-only" i18n>Search</span>
        </button>
        @if (bell()) {
          <a
            class="btn btn-ghost btn-icon bell"
            routerLink="/notifications"
            routerLinkActive
            ariaCurrentWhenActive="page"
          >
            <app-icon name="bell" [size]="26" [weight]="1.9" />
            <span class="sr-only" i18n>Notifications</span>
            @if (notifications.count(); as count) {
              <span class="dot" aria-hidden="true"></span>
              <span class="sr-only" i18n>({{ count }} new)</span>
            }
          </a>
        } @else if (kept()) {
          <a
            class="btn btn-ghost btn-icon"
            routerLink="/saved"
            routerLinkActive
            ariaCurrentWhenActive="page"
            data-testid="to-saved"
          >
            <app-icon name="save" [size]="26" />
            <span class="sr-only" i18n>Saved</span>
          </a>
        }
      </div>
      @if (!reading()) {
        @if (music) {
          <app-player-dock />
        }
        @if (!auth.isAuthenticated() && homeScreen.possible()) {
          <button
            type="button"
            class="btn btn-secondary to-home-screen"
            (click)="homeScreen.add()"
            data-testid="to-home-screen"
          >
            {{ homeScreenLabel }}
          </button>
        }
        <app-tab-bar [class.dark-area]="exploring()" [nav]="nav()" />
      }
    </app-shell>
  `,
})
export class MainLayout {
  protected readonly auth = inject(AuthService);
  private readonly instance = inject(Instance);
  private readonly workspaces = inject(WorkspaceService);
  protected readonly notifications = inject(Notifications);
  protected readonly homeScreen = inject(HomeScreen);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly config = inject(PLATFORM_CONFIG);

  protected readonly mine = MINE;
  protected readonly homeScreenLabel = homeScreenLabel();
  protected readonly music = this.instance.opens('track');

  /** A story covers the whole window. */
  protected readonly reading = signal(false);
  protected readonly managing = signal(MANAGING.test(this.router.url));

  /** Explore is dark on the light theme too, and so is the bar right below it. */
  protected readonly exploring = signal(EXPLORE.test(this.router.url));

  /** What is new for the person, unless this instance hides that page. */
  protected readonly bell = computed(
    () =>
      this.auth.isAuthenticated() &&
      shownPages(this.config, [{ label: '', link: '/notifications' }]).length > 0
  );

  /** The way to what a visitor saved in this browser. Whoever signed in has it in their menu. */
  protected readonly kept = computed(
    () =>
      !this.auth.loading() &&
      !this.auth.isAuthenticated() &&
      this.instance.publicAccess &&
      shownPages(this.config, [{ label: '', link: '/saved' }]).length > 0
  );

  protected readonly nav = computed<NavItem[]>(() => {
    const signedIn = this.auth.isAuthenticated();
    const slug = this.workspaces.current()?.slug;
    return [
      ...(signedIn || this.instance.publicAccess ? this.catalog() : []),
      { label: $localize`Studio`, link: slug ? ['/w', slug] : this.workspaces.home, key: 'studio' },
    ];
  });

  constructor() {
    this.notifications.watch();
    inject(Arrival);
    const history = inject(PageHistory);
    inject(DestroyRef).onDestroy(() => history.clear());
    fetchGameLibraries();
    const warmup = inject(ExploreWarmup);
    this.router.events.pipe(takeUntilDestroyed()).subscribe((event) => {
      if (!(event instanceof NavigationEnd)) return;
      const url = event.urlAfterRedirects;
      this.reading.set(/^\/stories\/[^/?#]+\/read(?:[?#]|$)/.test(url));
      this.managing.set(MANAGING.test(url));
      this.exploring.set(EXPLORE.test(url));
      warmup.navigate(url);
    });
  }

  /** Opens the list of everything, with its search ready to type in. */
  protected async search(): Promise<void> {
    const { listed, mixedCatalog } = this.instance;
    const page = mixedCatalog ? '/works' : listed.length === 1 ? '/' + listed[0].path : '/';
    // Not again where the list shows already, with what it was asked for.
    if (this.router.url.split(/[?#]/)[0] !== page) await this.router.navigateByUrl(page);
    afterNextRender(
      () => this.document.querySelector<HTMLInputElement>('main input[type="search"]')?.focus(),
      { injector: this.injector }
    );
  }

  /** Home where there are games and stories, then one page for everything or one for each kind. */
  private catalog(): NavItem[] {
    const { listed, listsWorks, mixedCatalog } = this.instance;
    const games = this.instance.lists('game');
    const home =
      games && this.instance.lists('story')
        ? [{ label: $localize`Home`, link: '/', key: 'home', exact: true }]
        : [];
    const everything = home.length
      ? { label: $localize`Discover`, link: '/works' }
      : { label: $localize`Discover`, link: '/', key: 'home', exact: true };
    return [
      ...home,
      ...(mixedCatalog
        ? [everything]
        : listed.map(({ label, path }) => ({ label, link: '/' + path }))),
      ...(listsWorks ? [{ label: $localize`Collections`, link: '/collections' }] : []),
      ...(this.instance.explored.length
        ? [{ label: $localize`Explore`, link: '/explore', exact: true }]
        : []),
    ];
  }
}
