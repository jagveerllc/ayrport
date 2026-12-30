import { inject } from '@angular/core';
import {
  type CanActivateFn,
  type CanMatchFn,
  type RedirectFunction,
  Router,
  type Routes,
} from '@angular/router';
import { authGuard } from '@jagveerllc/platform/auth';
import { filesPage, settingsPages, workspaceSettingsPages } from '@jagveerllc/platform/settings';
import {
  type RoutePolicy,
  WorkspaceHomePage,
  notFoundRoute,
  signInRoutes,
  workspaceGuard,
  workspaceHomeGuard,
} from '@jagveerllc/platform/shell';
import { unsavedChangesGuard } from '@jagveerllc/platform/ui';
import type { PublicationKind } from '@/api/types';
import { Instance, type Settings } from '@/core/instance';
import type { VisitKind } from '@/core/page-history';
import { media } from '@/core/kinds';
import type { PlayPage } from '@/features/games/player.page';
import type { StoryReaderPage } from '@/features/stories/story-reader.page';
import { draftGuard } from '@/features/studio/draft-guard';
import { MainLayout } from './main-layout';

const lists =
  (...kinds: PublicationKind[]): CanMatchFn =>
  () => {
    const instance = inject(Instance);
    return kinds.every((kind) => instance.lists(kind));
  };

const opens =
  (kind: PublicationKind): CanMatchFn =>
  () =>
    inject(Instance).opens(kind);

/** An instance without public access shows its titles only to people who have signed in. */
const audienceGuard: CanActivateFn = (route, state) =>
  inject(Instance).publicAccess || authGuard(route, state);

/** The pages that list titles. */
const LISTS = [...media.map(({ path }) => path), 'explore'];

/** What an instance may open first, and which of its features turns off which page. */
export function pages({ catalog, storyExcerpts }: Settings): RoutePolicy {
  const listed = media.filter(({ kind }) => catalog.discoverable.includes(kind));
  const open = [
    ...listed.map(({ path }) => path),
    ...(listed.some(({ kind }) => kind !== 'story' || storyExcerpts) ? ['explore'] : []),
  ];
  return {
    workspace: false,
    destinations: [
      ...LISTS,
      ...(catalog.discoverable.includes('image') ? ['images'] : []),
      'collections',
      'works',
      'studio',
    ],
    features: {
      ...Object.fromEntries(LISTS.map((path) => [path, 'discovery'])),
      'settings/explore': 'discovery',
      'explore/remixes': 'discovery',
      'settings/api-keys': 'apiKeys',
      works: 'discovery',
      collections: 'discovery',
      'collections/new': 'discovery',
      'collections/:id': 'discovery',
      'collections/:id/edit': 'discovery',
      saved: 'discovery',
      'u/:handle': 'discovery',
      'games/:gameId': 'delivery',
      'games/:gameId/play': 'delivery',
      'stories/:storyId': 'delivery',
      'stories/:storyId/read': 'delivery',
      'poetry/:id': 'delivery',
      'graphics/:id': 'delivery',
      images: 'discovery',
      'images/:id': 'delivery',
      'music/:id': 'delivery',
    },
    unavailable: [
      ...(!open.includes('explore') ? ['settings/explore'] : []),
      ...LISTS.filter((path) => !open.includes(path)),
      // Games and stories keep saves.
      ...(catalog.readable.some((kind) => kind === 'game' || kind === 'story') ? [] : ['me/saves']),
    ],
  };
}

/** What a page is on the way to a title and back (`PageHistory`). */
const visit = (kind: VisitKind) => ({ visit: kind });

// Old links include searches, shared editions and private Studio previews.
const legacyGraphics: RedirectFunction = ({ params, queryParams, fragment }) =>
  inject(Router).createUrlTree(params['id'] ? ['/graphics', params['id']] : ['/graphics'], {
    queryParams,
    fragment: fragment ?? undefined,
  });

const catalogRoutes: Routes = [
  { path: 'images', pathMatch: 'full', redirectTo: legacyGraphics },
  { path: 'images/:id', pathMatch: 'full', redirectTo: legacyGraphics },
  {
    path: '',
    title: $localize`Home`,
    data: visit('list'),
    pathMatch: 'full',
    canMatch: [lists('game', 'story')],
    loadComponent: () => import('./features/stories/discovery.page').then((m) => m.DiscoveryPage),
  },
  {
    path: '',
    title: $localize`Discover`,
    data: visit('list'),
    pathMatch: 'full',
    canMatch: [() => inject(Instance).mixedCatalog],
    loadComponent: () => import('./features/works/catalog.page').then((m) => m.CatalogPage),
  },
  {
    // The front page of an instance that has only one kind of title, or none.
    path: '',
    pathMatch: 'full',
    redirectTo: () => '/' + (inject(Instance).listed[0]?.path ?? 'studio'),
  },
  {
    path: 'works',
    title: $localize`Discover`,
    data: visit('list'),
    loadComponent: () => import('./features/works/catalog.page').then((m) => m.CatalogPage),
  },
  ...media.flatMap(({ kind, path, label: title }) => {
    // Games and stories have pages of their own.
    if (kind === 'game' || kind === 'story') return [];
    return [
      {
        path,
        title,
        data: { kind, ...visit('list') },
        canMatch: [lists(kind)],
        loadComponent: () => import('./features/works/catalog.page').then((m) => m.CatalogPage),
      },
      {
        path: `${path}/:id`,
        title,
        data: { kind, ...visit('title') },
        canMatch: [opens(kind)],
        loadComponent: () => import('./features/works/work.page').then((m) => m.WorkPage),
      },
    ];
  }),
  {
    path: 'collections',
    title: $localize`Collections`,
    data: visit('list'),
    loadComponent: () =>
      import('./features/collections/collections.page').then((m) => m.CollectionsPage),
  },
  ...[
    { path: 'collections/new', title: $localize`New collection` },
    { path: 'collections/:id/edit', title: $localize`Edit collection` },
  ].map((page) => ({
    ...page,
    data: visit('play'),
    canActivate: [authGuard],
    canDeactivate: [unsavedChangesGuard],
    loadComponent: () =>
      import('./features/collections/collection-editor.page').then((m) => m.CollectionEditorPage),
  })),
  {
    path: 'collections/:id',
    title: $localize`Collection`,
    data: visit('list'),
    loadComponent: () =>
      import('./features/collections/collection.page').then((m) => m.CollectionPage),
  },
  {
    path: 'saved',
    title: $localize`Saved`,
    data: visit('list'),
    loadComponent: () => import('./features/collections/saved.page').then((m) => m.SavedPage),
  },
  {
    // The page names itself after whom it shows.
    path: 'u/:handle',
    title: $localize`Profile`,
    data: visit('list'),
    loadComponent: () => import('./features/makers/maker.page').then((m) => m.MakerPage),
  },
  {
    path: 'stories',
    title: $localize`Stories`,
    data: { catalog: true, ...visit('list') },
    canMatch: [lists('story')],
    loadComponent: () => import('./features/stories/discovery.page').then((m) => m.DiscoveryPage),
  },
  {
    path: 'stories/:storyId',
    title: $localize`Story`,
    data: visit('title'),
    canMatch: [opens('story')],
    loadComponent: () =>
      import('./features/stories/story-detail.page').then((m) => m.StoryDetailPage),
  },
  {
    path: 'stories/:storyId/read',
    title: $localize`Read`,
    data: visit('play'),
    canMatch: [opens('story')],
    canDeactivate: [(reader: StoryReaderPage) => reader.canLeave()],
    loadComponent: () =>
      import('./features/stories/story-reader.page').then((m) => m.StoryReaderPage),
  },
  {
    path: 'explore/remixes',
    title: $localize`Make your own`,
    data: visit('list'),
    canMatch: [() => inject(Instance).showsStarters],
    loadComponent: () => import('./features/remixes/remixes.page').then((m) => m.RemixesPage),
  },
  {
    path: 'explore',
    title: $localize`Explore`,
    data: { layout: 'full' },
    canMatch: [() => inject(Instance).explored.length > 0],
    loadComponent: () => import('./features/explore/explore.page').then((m) => m.ExplorePage),
  },
  {
    path: 'games',
    title: $localize`Games`,
    data: visit('list'),
    canMatch: [lists('game')],
    loadComponent: () => import('./features/games/games.page').then((m) => m.GamesPage),
  },
  {
    path: 'jams',
    title: $localize`Game jams`,
    canMatch: [lists('game')],
    loadComponent: () => import('./features/jams/jams.page').then((m) => m.JamsPage),
  },
  {
    path: 'jams/:jamId',
    title: $localize`Game jam`,
    data: visit('list'),
    canMatch: [lists('game')],
    loadComponent: () => import('./features/jams/jam.page').then((m) => m.JamPage),
  },
  {
    path: 'games/:gameId',
    title: $localize`Game`,
    data: visit('title'),
    canMatch: [opens('game')],
    loadComponent: () => import('./features/games/game-detail.page').then((m) => m.GameDetailPage),
  },
  {
    path: 'games/:gameId/play',
    title: $localize`Play`,
    data: visit('play'),
    canMatch: [opens('game')],
    canDeactivate: [(player: PlayPage) => player.canLeave()],
    loadComponent: () => import('./features/games/player.page').then((m) => m.PlayPage),
  },
];

export const routes: Routes = [
  ...signInRoutes($localize`Discover what independent makers publish here, and publish your own.`),
  {
    path: '',
    component: MainLayout,
    children: [
      { path: '', canActivateChild: [audienceGuard], children: catalogRoutes },
      settingsPages([
        {
          path: 'settings/notifications',
          title: $localize`Notifications`,
          canActivate: [authGuard],
          loadComponent: () =>
            import('@jagveerllc/platform/notifications').then((m) => m.NotificationSettings),
        },
        {
          path: 'settings/explore',
          canMatch: [() => inject(Instance).explored.length > 0],
          canActivate: [audienceGuard],
          title: $localize`Feed and playback`,
          data: { keywords: 'types kinds sound mute story speed' },
          loadComponent: () =>
            import('./features/explore/explore-settings').then((m) => m.ExploreSettings),
        },
        {
          path: 'me/saves',
          title: $localize`My cloud saves`,
          data: { label: $localize`My saves` },
          canActivate: [authGuard],
          loadComponent: () => import('./features/saves/my-saves.page').then((m) => m.MySavesPage),
        },
        {
          path: 'me/data',
          title: $localize`Your data`,
          data: { keywords: 'delete privacy player name' },
          canActivate: [authGuard],
          loadComponent: () => import('./features/saves/my-data.page').then((m) => m.MyDataPage),
        },
        {
          path: 'settings/api-keys',
          title: $localize`API keys`,
          canActivate: [authGuard],
          loadComponent: () =>
            import('./features/workspaces/api-keys.page').then((m) => m.StudioKeysPage),
        },
        {
          path: 'connect',
          title: $localize`Connect an assistant`,
          canActivate: [authGuard],
          loadComponent: () => import('./connect.page').then((m) => m.ConnectAssistantPage),
        },
      ]),
      {
        path: 'notifications',
        title: $localize`Notifications`,
        canActivate: [authGuard],
        loadComponent: () =>
          import('@jagveerllc/platform/notifications').then((m) => m.NotificationsPage),
        data: {
          subtitle: $localize`Comments and replies, finished uploads, and what a moderator decided.`,
          emptyText: $localize`When someone comments on your work or replies to you, or an upload is ready, you hear about it here.`,
          filters: [
            {
              id: 'comments',
              label: $localize`Comments and replies`,
              kinds: ['comment', 'reply'],
            },
            { id: 'uploads', label: $localize`Uploads`, kinds: ['upload'] },
          ],
        },
      },
      {
        // The link that an assistant gives (`/send#…`) works without a sign-in.
        path: 'send',
        title: $localize`Add your files`,
        loadComponent: () => import('./send.page').then((m) => m.SendPage),
      },
      ...['shares', 'shares/:invitationId'].map((path) => ({
        // A share link lands here (`/shares/:id#token=…`). The page takes the token out of the address bar first, and asks
        // visitors to sign in itself.
        path,
        title: $localize`Shared with you`,
        loadComponent: () =>
          import('./features/shares/share-invitations.page').then((m) => m.ShareInvitationsPage),
      })),
      {
        path: 'studio',
        title: $localize`Studio`,
        component: WorkspaceHomePage,
        canActivate: [workspaceHomeGuard],
      },
      {
        path: 'w/:slug',
        canActivate: [workspaceGuard],
        children: [
          {
            path: '',
            title: $localize`Studio`,
            pathMatch: 'full',
            canDeactivate: [unsavedChangesGuard],
            loadComponent: () => import('./features/studio/studio.page').then((m) => m.StudioPage),
          },
          {
            path: 'games/:gameId',
            title: $localize`Studio`,
            canDeactivate: [draftGuard],
            loadComponent: () =>
              import('./features/studio/studio-game.page').then((m) => m.StudioGamePage),
          },
          {
            path: 'games/:gameId/write',
            title: $localize`Story editor`,
            canMatch: [
              () => inject(Instance).publishes('story') || inject(Instance).opens('story'),
            ],
            canDeactivate: [draftGuard],
            loadComponent: () =>
              import('./features/story-editor/story-editor.page').then((m) => m.StoryEditorPage),
          },
          {
            path: 'games/:gameId/design',
            title: $localize`Design`,
            canMatch: [
              () => inject(Instance).projectsEnabled && inject(Instance).publishes('game'),
            ],
            canDeactivate: [draftGuard],
            loadComponent: () =>
              import('./features/game-designer/design.page').then((m) => m.DesignPage),
          },
          // Links from before poems, graphics and tracks had the same page as games.
          { path: 'works/:gameId', redirectTo: 'games/:gameId' },
          workspaceSettingsPages([
            {
              path: 'settings/publishing',
              title: $localize`Publishing`,
              data: { keywords: 'plan upgrade' },
              loadComponent: () =>
                import('./features/workspaces/publishing.page').then((m) => m.PublishingPage),
            },
            filesPage(
              $localize`Storage counts the builds, pictures and recordings of all titles. Downloads count what people load to play, read, look at or hear them.`,
              'retained_bytes_mb'
            ),
          ]),
        ],
      },
      notFoundRoute(),
    ],
  },
];
