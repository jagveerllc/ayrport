import { inject } from '@angular/core';
import { type CanActivateFn, type CanMatchFn, Router, type Routes } from '@angular/router';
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
import { Instance, type Settings } from '@/core/instance';
import type { PageAbove, VisitKind } from '@/core/page-history';
import { toNamedAddress } from '@/features/works/work-pages';
import type { PlayPage } from '@/features/works/player.page';
import { draftGuard } from '@/features/studio/draft-guard';
import { MainLayout } from './main-layout';

const lists: CanMatchFn = () => inject(Instance).lists;
const opens: CanMatchFn = () => inject(Instance).opens;

/** An instance without public access shows its titles only to people who have signed in. */
const audienceGuard: CanActivateFn = (route, state) =>
  inject(Instance).publicAccess || authGuard(route, state);

/** Keep the public artifact and workspace permissions separate. */
export function pages({ catalog }: Settings): RoutePolicy {
  return {
    workspace: false,
    destinations: ['artifacts', 'explore', 'collections', 'studio'],
    features: {
      artifacts: 'discovery',
      explore: 'discovery',
      'settings/explore': 'discovery',
      'explore/remixes': 'discovery',
      'settings/api-keys': 'apiKeys',
      collections: 'discovery',
      'collections/new': 'discovery',
      'collections/:id': 'discovery',
      'collections/:id/edit': 'discovery',
      saved: 'discovery',
      'u/:handle': 'discovery',
      'artifacts/:workId': 'delivery',
      'artifacts/:workId/open': 'delivery',
      'u/:handle/:slug': 'delivery',
      'u/:handle/:slug/open': 'delivery',
    },
    unavailable: [
      ...(catalog.discoverable ? [] : ['artifacts', 'explore', 'settings/explore']),
      ...(catalog.readable ? [] : ['me/saves']),
    ],
  };
}

/** What a page is on the way to a title and back (`PageHistory`). */
const visit = (kind: VisitKind) => ({ visit: kind });
/** From the address where a title plays to the one of its page. */
const titleOf: PageAbove = (url) => url.replace(/\/open(?=[?#]|$)/, '');

/**
 * Every kind of title once had pages of its own. Those titles are gone, so an old link opens the list of what is like
 * them. docker/nginx answers whoever comes from outside the same.
 */
const FORMER: Routes = Object.entries({
  works: '/artifacts',
  games: '/artifacts?category=game',
  stories: '/artifacts?category=story',
  poetry: '/artifacts?category=poem',
  graphics: '/artifacts?category=picture',
  images: '/artifacts?category=picture',
  music: '/artifacts?category=music',
}).map(([path, redirectTo]) => ({ path, redirectTo }));

/** Explore can still be asked for a scene of a story. */
const formerScene: CanMatchFn = () => {
  const router = inject(Router);
  const { story } = router.currentNavigation()?.extractedUrl.queryParams ?? {};
  return story ? router.parseUrl('/artifacts?category=story') : true;
};

const catalogRoutes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    redirectTo: ({ queryParams, fragment }) =>
      inject(Router).createUrlTree([inject(Instance).lists ? '/artifacts' : '/studio'], {
        queryParams,
        fragment: fragment ?? undefined,
      }),
  },
  ...FORMER,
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
    path: 'explore/remixes',
    title: $localize`Make your own`,
    data: visit('list'),
    canMatch: [() => inject(Instance).canRemix],
    loadComponent: () => import('./features/remixes/remixes.page').then((m) => m.RemixesPage),
  },
  {
    path: 'explore',
    title: $localize`Explore`,
    data: { layout: 'full', above: (() => '/artifacts') satisfies PageAbove },
    canMatch: [lists, formerScene],
    loadComponent: () => import('./features/explore/explore.page').then((m) => m.ExplorePage),
  },
  {
    path: 'artifacts',
    title: $localize`Discover`,
    data: visit('list'),
    canMatch: [lists],
    loadComponent: () => import('./features/works/works.page').then((m) => m.WorksPage),
  },
  {
    path: 'jams',
    title: $localize`Game jams`,
    canMatch: [lists],
    loadComponent: () => import('./features/jams/jams.page').then((m) => m.JamsPage),
  },
  {
    path: 'jams/:jamId',
    title: $localize`Game jam`,
    data: visit('list'),
    canMatch: [lists],
    loadComponent: () => import('./features/jams/jam.page').then((m) => m.JamPage),
  },
  // A title's page has its maker's name and its own in its address. The address with its ID leads there.
  ...['artifacts/:workId', 'u/:handle/:slug'].flatMap((path): Routes => {
    const canActivate = path.startsWith('u/') ? [] : [toNamedAddress];
    return [
      {
        path,
        title: $localize`Artifact`,
        data: visit('title'),
        canMatch: [opens],
        canActivate,
        loadComponent: () =>
          import('./features/works/work-detail.page').then((m) => m.WorkDetailPage),
      },
      {
        path: `${path}/open`,
        title: $localize`Open`,
        data: { ...visit('play'), above: titleOf },
        canMatch: [opens],
        canActivate,
        canDeactivate: [(player: PlayPage) => player.canLeave()],
        loadComponent: () => import('./features/works/player.page').then((m) => m.PlayPage),
      },
    ];
  }),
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
          canMatch: [() => inject(Instance).lists],
          canActivate: [audienceGuard],
          title: $localize`Feed and playback`,
          data: { keywords: 'order sound mute previews' },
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
            path: 'works/:workId',
            title: $localize`Studio`,
            data: { project: true },
            canDeactivate: [unsavedChangesGuard],
            loadComponent: () =>
              import('./features/studio/studio-work.page').then((m) => m.StudioWorkPage),
          },
          {
            path: 'works/:workId/edit',
            data: { project: true },
            title: $localize`Studio`,
            canMatch: [() => inject(Instance).artifactStudioEnabled],
            canDeactivate: [draftGuard],
            loadComponent: () =>
              import('./features/artifact/workspace.page').then((m) => m.ArtifactWorkspacePage),
          },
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
