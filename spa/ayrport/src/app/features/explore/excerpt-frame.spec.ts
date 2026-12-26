import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { ExcerptFrame } from './excerpt-frame';

const origin = 'https://story.example.test';
const path = '/api/stories/story/excerpts/window/launch';
const launch = {
  launchId: 'launch-1',
  entry: 'excerpt',
  slug: 'blue-window',
  embedUrl: origin + '/__gamelet#ticket=temporary',
  contentOrigin: origin,
  bridgeNonce: 'session_0123456789',
  canSave: false,
};

function setup(preview = false, startHidden = false) {
  const auth = new StubAuthProvider().signIn();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideTestInstance(),
      provideStubAuth(auth),
    ],
  });
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(startHidden);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(ExcerptFrame);
  const states: string[] = [];
  fixture.componentInstance.stateChange.subscribe((state) => states.push(state));
  for (const [name, value] of Object.entries({
    gameId: 'story',
    gameletId: 'window',
    revisionId: 'revision',
    title: 'The blue window',
    slug: 'blue-window',
    preview,
  }))
    fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  const show = (value: boolean) => {
    hidden.mockReturnValue(!value);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.detectChanges();
  };
  const el = fixture.nativeElement as HTMLElement;
  if (startHidden) {
    http.expectNone(path);
    expect(el.querySelector('iframe')).toBeNull();
    show(true);
  }
  const frame = el.querySelector('iframe')!;
  const child = { location: { replace: vi.fn() }, postMessage: vi.fn() };
  Object.defineProperty(frame, 'contentWindow', { value: child });
  const ticket = http.expectOne(path);
  expect(ticket.request.body).toEqual({ revisionId: 'revision', preview });
  function send(
    type: string,
    fields: Record<string, unknown> = {},
    source: unknown = child,
    from = origin
  ) {
    const event = new MessageEvent('message', {
      origin: from,
      data: {
        channel: 'ayrport.excerpt.v1',
        slug: launch.slug,
        nonce: launch.bridgeNonce,
        type,
        ...fields,
      },
    });
    Object.defineProperty(event, 'source', { value: source });
    window.dispatchEvent(event);
    fixture.detectChanges();
  }
  return { ticket, fixture, states, show, child, frame, send, http };
}

describe('ExcerptFrame', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });
  it('requires a hello from the exact launch, followed by ready, before accepting a neutral end', () => {
    const { ticket, fixture, states, child, send, http } = setup();
    ticket.flush(launch);
    expect(new URL(child.location.replace.mock.calls[0][0]).hash).toContain(
      'ayrport_nonce=session_0123456789'
    );
    send('hello', {}, window);
    send('hello', {}, child, location.origin);
    send('hello', { nonce: 'old' });
    send('hello', { slug: 'different' });
    send('ready');
    expect(child.postMessage).not.toHaveBeenCalled();
    send('hello');
    expect(child.postMessage).toHaveBeenCalledWith(
      expect.objectContaining({
        type: 'initialize',
        payload: { paused: false, muted: true, reducedMotion: false },
      }),
      origin
    );
    send('finished');
    send('ready');
    send('started');
    send('completed', { channel: 'ayrport.gamelet.v1', payload: { outcome: 'won' } });
    send('save', { data: 'test' });
    expect(states).toEqual(['loading', 'ready', 'started']);
    send('finished');
    send('finished');
    expect(states).toEqual(['loading', 'ready', 'started', 'completed']);
    http.expectNone(() => true);
    fixture.componentInstance.restart();
    expect(child.postMessage).toHaveBeenCalledWith(
      expect.objectContaining({ type: 'restart' }),
      origin
    );
    send('started');
    expect(states.at(-1)).toBe('started');
    fixture.destroy();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ type: 'dispose' }),
      origin
    );
  });
  it('waits for visibility, pauses in place, keeps the final passage readable and cancels stale launches', () => {
    const { ticket, fixture, show, child, frame, send, http } = setup(true, true);
    ticket.flush(launch);
    send('hello');
    send('ready');
    send('started');
    show(false);
    expect(frame.inert).toBe(true);
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ type: 'pause' }),
      origin
    );
    show(true);
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ type: 'resume' }),
      origin
    );
    fixture.componentRef.setInput('muted', false);
    fixture.detectChanges();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ type: 'mute', payload: { muted: false } }),
      origin
    );
    send('finished');
    expect(frame.inert).toBe(false);
    fixture.componentRef.setInput('revisionId', 'another');
    fixture.detectChanges();
    expect(frame.isConnected).toBe(false);
    const replacement = http.expectOne(path);
    fixture.destroy();
    expect(replacement.cancelled).toBe(true);
  });
  it.each([
    { canSave: true },
    { entry: 'project' },
    { slug: 'different' },
    { contentOrigin: location.origin },
  ])('refuses mismatched launches %o before running any code', (override) => {
    const { ticket, fixture, states, child } = setup();
    ticket.flush({ ...launch, ...override });
    expect(states.at(-1)).toBe('error');
    expect(child.location.replace).not.toHaveBeenCalled();
    fixture.destroy();
  });
});
