import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withRouterConfig } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { StubAuthProvider, provideStubAuth } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import { PageHistory } from './page-history';

@Component({ template: '' })
class Page {}

/** The app in a tab where the person was somewhere else before. */
function arrive(url: string): Promise<Router> {
  history.pushState(null, '', '/elsewhere');
  history.pushState(null, '', url);
  return start();
}

/** Loads the app in the tab as it is. */
async function start(): Promise<Router> {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      provideRouter(
        [
          {
            path: 'title/open',
            component: Page,
            data: { visit: 'play', above: () => '/title' },
          },
          { path: '**', component: Page },
        ],
        withRouterConfig({ canceledNavigationResolution: 'computed' })
      ),
      provideTestInstance(),
      provideStubAuth(new StubAuthProvider()),
      provideTestWorkspaces([]),
    ],
  });
  TestBed.inject(PageHistory);
  await RouterTestingHarness.create();
  const router = TestBed.inject(Router);
  router.initialNavigation();
  await vi.waitFor(() => expect(router.navigated).toBe(true));
  return router;
}

const back = async (router: Router, url: string) => {
  history.back();
  await vi.waitFor(() => expect([router.url, location.pathname]).toEqual([url, url]));
};

describe('the way back from a page that runs works', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('leads to the page above it for somebody who came from elsewhere', async () => {
    const router = await arrive('/title/open?chapter=two');
    expect(router.url).toBe('/title/open?chapter=two');
    expect(location.search).toBe('?chapter=two');
    await back(router, '/title');
  });

  it('is the same after the page was loaded again', async () => {
    await arrive('/title/open');
    const entries = history.length;
    const router = await start();
    expect(history.length).toBe(entries);
    await back(router, '/title');
  });

  it('gets no entry in Chromium, or on another page', async () => {
    vi.stubGlobal('navigator', Object.assign(Object.create(navigator), { userAgentData: {} }));
    await arrive('/title/open');
    expect(history.state.above).toBeUndefined();
    vi.unstubAllGlobals();
    await arrive('/title');
    expect(history.state.above).toBeUndefined();
  });

  it('keeps the entries of the app itself', async () => {
    const router = await arrive('/list');
    await router.navigateByUrl('/title/open');
    expect(history.state.above).toBeUndefined();
    await back(router, '/list');
  });
});
