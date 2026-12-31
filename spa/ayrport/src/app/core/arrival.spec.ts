import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { Arrival } from './arrival';
import { provideTestInstance } from './instance.testing';

@Component({ template: '' })
class Page {}

/** A visit that starts on a page, after another site or none. */
function visit(referrer: string) {
  vi.spyOn(document, 'referrer', 'get').mockReturnValue(referrer);
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: '**', component: Page }]),
      provideTestInstance({
        signIn: { authority: 'https://id.example.test/realms/x', clientId: 'x' },
      }),
    ],
  });
  const arrival = TestBed.inject(Arrival);
  const router = TestBed.inject(Router);
  return { arrival, open: (path: string) => router.navigateByUrl(path) };
}

describe('Arrival', () => {
  afterEach(() => vi.restoreAllMocks());

  it.each([
    ['', 'link'],
    ['https://www.example.com/', 'example.com'],
    ['https://news.example.org:8443/item?id=1', 'news.example.org'],
    [`${location.origin}/api/pages/titles/g-1/card`, 'embed'],
    [`${location.origin}/explore`, 'explore'],
    [`${location.origin}/artifacts`, 'here'],
    ['android-app://com.example/', 'com.example'],
  ])('a visit from "%s" that starts at a title comes from %s', async (referrer, source) => {
    const { arrival, open } = visit(referrer);
    await open('/u/ada/rocket-run?preview=0#comments');
    await open('/u/ada/rocket-run/open');
    expect(arrival.source('/u/ada/rocket-run')).toBe(source);
  });

  it('keeps how each title was found first', async () => {
    const { arrival, open } = visit('https://example.com/');
    await open('/artifacts/g-1');
    await open('/u/ada');
    await open('/explore?work=g-2');
    await open('/artifacts/g-2');
    await open('/artifacts');
    await open('/artifacts/s-1/open');
    await open('/explore');
    await open('/artifacts/p-1');
    await open('/artifacts/g-1');
    await open('/artifacts/g-2');
    const titles = ['g-1', 'g-2', 's-1', 'p-1', 'g-9'];
    expect(titles.map((id) => arrival.source(`/artifacts/${id}`))).toEqual([
      'example.com',
      'explore',
      'here',
      'explore',
      'here',
    ]);
  });

  it('keeps nothing on the device, so signing in on the way hides where the visit began', async () => {
    const kept = () => sessionStorage.length + localStorage.length;
    const before = kept();
    const { arrival, open } = visit('https://id.example.test/');
    await open('/auth/callback?code=x');
    await open('/artifacts/g-1');
    expect(arrival.source('/artifacts/g-1')).toBe('link');
    expect(kept()).toBe(before);
  });
});
