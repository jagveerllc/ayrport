import { Component, inject } from '@angular/core';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { toNamedAddress, WorkPages } from './work-pages';

const loaded: Promise<unknown>[] = [];
@Component({ template: '' })
class Page {
  constructor() {
    loaded.push(inject(WorkPages).load(inject(ActivatedRoute).snapshot.paramMap));
  }
}

const moon = { id: 'w-1', slug: 'moon', maker: { handle: 'ada' } };

async function visit(address: string, answer?: object) {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([
        { path: 'artifacts/:workId', component: Page, canActivate: [toNamedAddress] },
        { path: 'artifacts/:workId/open', component: Page, canActivate: [toNamedAddress] },
        { path: 'u/:handle/:slug', component: Page },
        { path: 'u/:handle/:slug/open', component: Page },
      ]),
    ],
  });
  const http = TestBed.inject(HttpTestingController);
  const shown = RouterTestingHarness.create(address);
  if (answer) (await vi.waitFor(() => http.expectOne('/api/works/w-1'))).flush(answer);
  await shown;
  return { http, url: TestBed.inject(Router).url };
}

describe('the address of a work by its ID', () => {
  beforeEach(() => (loaded.length = 0));
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('leads to the one with its maker, which asks for nothing twice', async () => {
    const { url } = await visit('/artifacts/w-1?chapter=two#comments', moon);
    expect(url).toBe('/u/ada/moon?chapter=two#comments');
    expect(await loaded[0]).toEqual(moon);
  });

  it('leads to its start too', async () => {
    const { url } = await visit('/artifacts/w-1/open?room=r-1', moon);
    expect(url).toBe('/u/ada/moon/open?room=r-1');
  });

  it('stays for somebody who can’t see its maker', async () => {
    const { url, http } = await visit('/artifacts/w-1', { ...moon, maker: null });
    expect(url).toBe('/artifacts/w-1');
    http.expectOne('/api/works/w-1');
  });

  it('stays for a maker’s own test of a version', async () => {
    const { url, http } = await visit('/artifacts/w-1/open?preview=true&release=r-2');
    expect(url).toBe('/artifacts/w-1/open?preview=true&release=r-2');
    http.expectOne('/api/works/w-1');
  });

  it('finds a title by its maker and its name', async () => {
    const { http } = await visit('/u/ada/moon');
    http.expectOne('/api/makers/ada/works/moon');
  });
});
