import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { TitleUnavailableComponent } from './title-unavailable';

const refusal = (status: number, error: unknown = null) => new HttpErrorResponse({ status, error });

function show(failure: unknown, signedIn = false) {
  TestBed.configureTestingModule({
    providers: [
      provideTestApp({ auth: signedIn ? new StubAuthProvider().signIn() : new StubAuthProvider() }),
    ],
  });
  const fixture = TestBed.createComponent(TitleUnavailableComponent);
  fixture.componentRef.setInput('failure', failure);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    heading: element.querySelector('[role="heading"]')!.textContent,
    text: element.querySelector('[role="alert"]')!.textContent,
    actions: [...element.querySelectorAll('a, button')].map((action) => action.textContent!.trim()),
  };
}

describe('TitleUnavailableComponent', () => {
  it.each([
    ['a dropped connection', refusal(0), 'The title couldn’t open', ['Try again']],
    ['a server that is restarting', refusal(503), 'The title couldn’t open', ['Try again']],
    [
      'too many requests',
      refusal(429, { code: 'rate-limited' }),
      'The title couldn’t open',
      ['Try again'],
    ],
    [
      'a refusal',
      refusal(404, { code: 'not-found' }),
      'This title is unavailable',
      ['Sign in to check access'],
    ],
    ['an offline game', refusal(404, { code: 'title-offline' }), 'This title is offline', []],
    ['spent downloads', refusal(429, { code: 'download-limit' }), 'Play is paused', []],
    [
      'a visitor who downloaded their share',
      refusal(429, { code: 'visitor-download-limit' }),
      'Play is paused',
      ['Sign in to check access'],
    ],
    ['the page’s own words', 'Your account changed.', 'This title was closed', ['Try again']],
  ])('explains %s', (_, failure, heading, actions) => {
    expect(show(failure)).toMatchObject({ heading, actions });
  });

  it('uses the server’s words for paused play', () => {
    const detail = 'Play returns on the 1st.';
    expect(show(refusal(429, { code: 'download-limit', detail })).text).toBe(detail);
  });

  it('offers a signed-in person no sign-in', () => {
    expect(show(refusal(404), true).actions).toEqual([]);
  });
});
