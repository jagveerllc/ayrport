import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type {
  ActivatedRouteSnapshot,
  CanActivateFn,
  CanMatchFn,
  PartialMatchRouteSnapshot,
  Route,
  RouterStateSnapshot,
} from '@angular/router';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { authGuard } from '@jagveerllc/platform/auth';
import { instanceRoutes, workspaceGuard, workspaceHomeGuard } from '@jagveerllc/platform/shell';
import { provideStubAuth, StubAuthProvider, testConfig } from '@jagveerllc/platform/testing';
import type { PublicationKind } from '@/api/types';
import { provideTestInstance, type TestInstance } from '@/core/instance.testing';
import { KeptPages } from '@/core/page-history';
import { pages, routes } from './app.routes';

const shell = routes.find((route) => route.path === '')!.children!;
const catalog = shell[0];
/** The pages under the bar by path. The first of several with the same path. */
const byPath = new Map(
  [
    ...catalog.children!,
    ...shell.slice(1).flatMap((route) => (route.data?.['settings'] ? route.children! : [route])),
  ]
    .reverse()
    .map((route) => [route.path!, route])
);
const page = (path: string): Route => byPath.get(path)!;

function setup(config: TestInstance): void {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      provideTestInstance(config),
      provideStubAuth(new StubAuthProvider()),
    ],
  });
}

/** Whether the route can be opened on this instance. */
function matches(path: string, config: TestInstance = {}): boolean {
  setup(config);
  return (page(path).canMatch ?? []).every((guard) =>
    TestBed.runInInjectionContext(() =>
      (guard as CanMatchFn)(page(path), [], {} as PartialMatchRouteSnapshot)
    )
  );
}

describe('routes', () => {
  it('asks before the catalog, a title and the player only without public access', async () => {
    const guard = catalog.canActivateChild![0] as CanActivateFn;
    const visit = (config: TestInstance) => {
      setup(config);
      return TestBed.runInInjectionContext(() =>
        guard({} as ActivatedRouteSnapshot, { url: '/artifacts' } as RouterStateSnapshot)
      );
    };

    expect(await visit({})).toBe(true);
    expect(await visit({ customization: { features: { publicAccess: false } } })).toBeInstanceOf(
      UrlTree
    );
    for (const path of ['explore', 'artifacts', 'artifacts/:gameId/open'])
      expect(catalog.children!.map((route) => route.path)).toContain(path);
  });

  it('puts the studio and its workspaces behind sign-in; invitation pages ask on the page', () => {
    expect(page('studio').canActivate).toEqual([workspaceHomeGuard]);
    expect(page('w/:slug').canActivate).toEqual([workspaceGuard]);
    // A link's token must leave the address bar before a sign-in redirect could carry it along.
    for (const path of ['shares', 'shares/:invitationId'])
      expect(page(path).canActivate, path).toBeUndefined();
  });

  it('has the settings of a browser for visitors, and the rest behind sign-in', () => {
    expect(page('settings').canActivate).toBeUndefined();
    expect(page('settings/explore').canActivate).toEqual(catalog.canActivateChild);
    for (const path of ['me/saves', 'me/data', 'settings/notifications', 'connect'])
      expect(page(path).canActivate, path).toEqual([authGuard]);
  });

  it('keeps direct links from loading the key manager when API keys are disabled', () => {
    const keyRoute = (apiKeys: boolean) => {
      const { customization } = testConfig({ customization: { features: { apiKeys } } });
      const tree = instanceRoutes(routes, customization, listing());
      return tree
        .find((route) => route.path === '')!
        .children!.find((route) => route.data?.['settings'])!
        .children!.find((route) => route.path === 'settings/api-keys')!;
    };
    expect(keyRoute(true).loadComponent).toBeDefined();
    expect(keyRoute(false).loadComponent).toBeUndefined();
  });

  it('separates public discovery from private delivery', () => {
    for (const path of ['artifacts', 'artifacts/:gameId', 'artifacts/:gameId/open']) {
      expect(matches(path, { kinds: [] })).toBe(false);
      expect(matches(path, { kinds: [], catalog: { readable: ['game'] } })).toBe(
        path !== 'artifacts'
      );
      expect(matches(path, { kinds: [], catalog: { discoverable: ['game'] } })).toBe(
        path === 'artifacts'
      );
    }
    expect(listing().unavailable).toContain('artifacts');
    expect(listing('game').unavailable).not.toContain('artifacts');
  });

  it.each([
    ['/works?sort=new', '/artifacts'],
    ['/works/w-1', '/artifacts'],
    ['/games', '/artifacts?category=game'],
    ['/games/g-1', '/artifacts?category=game'],
    ['/games/g-1/play?room=r-1', '/artifacts?category=game'],
    ['/stories', '/artifacts?category=story'],
    ['/stories/s-1/read/2', '/artifacts?category=story'],
    ['/poetry/p-1', '/artifacts?category=poem'],
    ['/graphics/a-1', '/artifacts?category=illustration'],
    ['/images/a-1', '/artifacts?category=illustration'],
    ['/music/m-1', '/artifacts?category=music'],
    ['/explore?story=s-1&scene=2', '/artifacts?category=story'],
    ['/explore?work=w-1', '/artifacts'],
    ['/?tag=new#top', '/artifacts?tag=new#top'],
  ])('leads the old address %s to the list', async (from, to) => {
    @Component({ template: '' })
    class Empty {}
    const stand = (list: Route[]): Route[] =>
      list.map((route) => ({
        ...route,
        ...(route.loadComponent && { loadComponent: undefined, component: Empty }),
        ...(route.children && { children: stand(route.children) }),
      }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter(stand(catalog.children!)),
        provideTestInstance({}),
        provideStubAuth(new StubAuthProvider()),
      ],
    });
    await RouterTestingHarness.create(from);
    expect(TestBed.inject(Router).url).toBe(to);
  });

  it('opens the starter gallery only for an enabled and editable medium', () => {
    expect(matches('explore/remixes', { kinds: ['game'], remixesEnabled: true })).toBe(false);
    expect(
      matches('explore/remixes', { kinds: ['game'], remixesEnabled: true, projectsEnabled: true })
    ).toBe(true);
  });

  it('only exposes the feed when artifact discovery is enabled', () => {
    expect(listing().unavailable).toContain('explore');
    expect(listing().unavailable).toContain('settings/explore');
    expect(listing('game').features?.['settings/explore']).toBe('discovery');
    for (const path of ['settings/explore', 'explore']) {
      expect(matches(path, { kinds: [] })).toBe(false);
      expect(matches(path, { kinds: ['game'] })).toBe(true);
    }
  });

  it('loads every page', async () => {
    const all = (list: Route[]): Route[] =>
      list.flatMap((route) => [route, ...all(route.children ?? [])]);
    const lazy = all(routes).filter((route) => route.loadComponent);
    await Promise.all(
      lazy.map(async (route) => {
        expect(await route.loadComponent!(), route.path).toBeTruthy();
      })
    );
  }, 20000);

  it('shows a missing page under the header for unknown addresses', () => {
    expect(shell.at(-1)).toMatchObject({ path: '**', title: 'Page not found' });
  });
});

/** The pages of an instance that lists these. */
function listing(...discoverable: PublicationKind[]) {
  const catalog = { enabledKinds: [], readable: [], publishable: [], labels: {}, discoverable };
  return pages({ catalog, gameLibraries: [] });
}

it('keeps a project mounted only for the same workspace and title', () => {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const reuse = TestBed.inject(KeptPages);
  const routeConfig = { path: 'games/:gameId/edit', data: { project: true } };
  const page = (gameId: string, slug = 'personal') =>
    ({
      routeConfig,
      params: { gameId, slug },
      paramMap: { keys: ['gameId', 'slug'] },
    }) as unknown as ActivatedRouteSnapshot;
  expect(reuse.shouldReuseRoute(page('one'), page('one'))).toBe(true);
  expect(reuse.shouldReuseRoute(page('one'), page('two'))).toBe(false);
  expect(reuse.shouldReuseRoute(page('one'), page('one', 'team'))).toBe(false);
});
