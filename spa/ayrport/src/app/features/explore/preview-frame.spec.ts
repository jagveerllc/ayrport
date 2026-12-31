import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { PreviewFrameComponent } from './preview-frame';
import { PreviewLaunchService } from './preview-launch';

const origin = 'https://game.example.test';
const nonce = 'session_0123456789';
const path = '/api/works/game/previews/moon';
const launch = {
  launchId: 'launch-1',
  embedUrl: origin + '/__preview#ticket=temporary',
  contentOrigin: origin,
  bridgeNonce: nonce,
  canSave: true,
  mode: 'challenge' as const,
};

const round = (outcome: string) => ({ outcome, seconds: expect.any(Number) });

function setup(preview = false) {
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
  const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(false);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(PreviewFrameComponent);
  for (const [name, value] of Object.entries({
    workId: 'game',
    previewId: 'moon',
    revisionId: 'rev',
    title: 'Moon',
    preview,
    muted: false,
  }))
    fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const iframe = el.querySelector('iframe')!;
  const child = { location: { replace: vi.fn() }, postMessage: vi.fn() };
  Object.defineProperty(iframe, 'contentWindow', { value: child });
  const ticket = http.expectOne(path + '/launch');
  expect(ticket.request.body).toEqual({ revisionId: 'rev', preview });
  function send(
    event: string,
    overrides: { from?: unknown; nonce?: string; origin?: string; outcome?: string } = {}
  ) {
    const message = new MessageEvent('message', {
      origin: overrides.origin ?? origin,
      data: {
        type: 'ayrport.gamelet.v1',
        nonce: overrides.nonce ?? nonce,
        event,
        payload: { outcome: overrides.outcome ?? 'won' },
      },
    });
    Object.defineProperty(message, 'source', { value: overrides.from ?? child });
    window.dispatchEvent(message);
  }
  return { auth, hidden, http, fixture, iframe, child, ticket, send };
}

describe('PreviewFrameComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('stops plain previews when covered and never accepts a win from a clip', () => {
    const { fixture, http, iframe, ticket, send } = setup();
    ticket.flush({ ...launch, canSave: false, mode: 'clip' });
    send('ready');
    fixture.detectChanges();
    expect(iframe.allow).toContain("autoplay 'none'");
    expect(iframe.className).not.toContain('opacity-0');
    send('completed');
    http.expectNone(path + '/launches/launch-1/complete');
    fixture.componentRef.setInput('paused', true);
    fixture.detectChanges();
    expect(iframe.isConnected).toBe(false);
    fixture.componentRef.setInput('paused', false);
    fixture.detectChanges();
    http.expectOne(path + '/launch');
  });

  it('initializes only the isolated child and suspends on visibility or host pause', () => {
    const { fixture, hidden, iframe, child, ticket, send } = setup();
    ticket.flush(launch);
    const fragment = new URLSearchParams(
      new URL(child.location.replace.mock.calls[0][0]).hash.slice(1)
    );
    expect(fragment.get('ayrport_origin')).toBe(location.origin);
    expect(fragment.get('ayrport_nonce')).toBe(nonce);
    iframe.dispatchEvent(new Event('load'));
    expect(child.postMessage).toHaveBeenCalledWith(
      {
        type: 'ayrport.gamelet.v1',
        event: 'initialize',
        nonce,
        payload: expect.objectContaining({ autoplay: true, muted: false, paused: false }),
      },
      origin
    );
    send('ready');
    fixture.componentRef.setInput('paused', true);
    fixture.detectChanges();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'pause' }),
      origin
    );
    hidden.mockReturnValue(true);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.componentRef.setInput('paused', false);
    fixture.detectChanges();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'pause' }),
      origin
    );
    hidden.mockReturnValue(false);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.detectChanges();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'resume' }),
      origin
    );
    fixture.destroy();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'dispose' }),
      origin
    );
  });

  it('records exactly one verified win after readiness, even if the viewer swipes away', () => {
    const { http, fixture, ticket, send } = setup();
    ticket.flush(launch);
    send('completed');
    send('ready');
    send('completed', { from: window });
    send('completed', { origin: location.origin });
    send('completed', { nonce: 'stale' });
    send('completed', { outcome: 'invalid' });
    http.expectNone((r) => r.url.endsWith('/complete'));
    send('completed');
    send('completed');
    const complete = http.expectOne(path + '/launches/launch-1/complete');
    expect(complete.request.body).toEqual({ outcome: 'won' });
    fixture.destroy();
    expect(complete.cancelled).toBe(false);
    complete.flush({ completed: true, firstWin: true, achievementId: null });
  });

  it('awards an early result once without pausing, then waits for matching completion', () => {
    const { fixture, http, ticket, child, send } = setup();
    const finished = vi.fn();
    fixture.componentInstance.finished.subscribe(finished);
    ticket.flush({ ...launch, entry: 'project' });
    send('result');
    send('ready');
    send('started');
    fixture.detectChanges();
    send('result', { nonce: 'stale' });
    send('result', { from: window });
    send('result', { origin: location.origin });
    send('result', { outcome: 'unknown' });
    expect(fixture.componentInstance.showedResult).toBe(false);
    http.expectNone((r) => r.url.endsWith('/complete'));
    child.postMessage.mockClear();
    send('result');
    send('result');
    const complete = http.expectOne(path + '/launches/launch-1/complete');
    expect(complete.request.body).toEqual({ outcome: 'won' });
    complete.flush({ completed: true, firstWin: true, achievementId: null });
    send('completed', { outcome: 'lost' });
    fixture.detectChanges();
    expect(finished).not.toHaveBeenCalled();
    expect(child.postMessage).not.toHaveBeenCalled();
    send('completed');
    send('completed');
    send('result');
    expect(finished).toHaveBeenCalledExactlyOnceWith(round('won'));
    http.expectNone((r) => r.url.endsWith('/complete'));
  });

  it('distinguishes in-game celebrations from legacy completion across replay', () => {
    const { fixture, ticket, send } = setup(true);
    const shown: boolean[] = [];
    const frame = fixture.componentInstance;
    frame.finished.subscribe(() => shown.push(frame.showedResult));
    ticket.flush(launch);
    send('ready');
    send('started');
    send('result');
    expect(frame.showedResult).toBe(true);
    send('completed');
    expect(frame.showedResult).toBe(true);
    frame.restart();
    expect(frame.showedResult).toBe(false);
    send('started');
    send('completed');
    expect(shown).toEqual([true, false]);
  });

  it('keeps a pending win when the player swipes away during the celebration', () => {
    vi.useFakeTimers();
    const { fixture, http, ticket, send } = setup();
    const step = vi.fn();
    const finished = vi.fn();
    fixture.componentInstance.step.subscribe(step);
    fixture.componentInstance.finished.subscribe(finished);
    ticket.flush(launch);
    send('ready');
    send('started');
    send('result');
    const complete = http.expectOne(path + '/launches/launch-1/complete');
    send('next');
    expect(step).toHaveBeenCalledExactlyOnceWith(1);
    fixture.destroy();
    expect(complete.cancelled).toBe(false);
    complete.flush({ completed: true, firstWin: true, achievementId: null });
    vi.advanceTimersByTime(6000);
    expect(finished).not.toHaveBeenCalled();
  });

  it('counts only active time towards fallback and rejects conflicting wins', () => {
    vi.useFakeTimers();
    const { fixture, ticket, send, hidden, child } = setup();
    const finished = vi.fn();
    fixture.componentInstance.finished.subscribe(finished);
    ticket.flush(launch);
    send('ready');
    // A round's time stands still while it is paused, and ends with the first result.
    vi.advanceTimersByTime(700);
    send('started');
    vi.advanceTimersByTime(1000);
    fixture.componentRef.setInput('paused', true);
    fixture.detectChanges();
    vi.advanceTimersByTime(9000);
    fixture.componentRef.setInput('paused', false);
    fixture.detectChanges();
    vi.advanceTimersByTime(500);
    send('result', { outcome: 'lost' });
    vi.advanceTimersByTime(2000);
    fixture.componentRef.setInput('paused', true);
    fixture.detectChanges();
    vi.advanceTimersByTime(9000);
    hidden.mockReturnValue(true);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.componentRef.setInput('paused', false);
    fixture.detectChanges();
    vi.advanceTimersByTime(9000);
    hidden.mockReturnValue(false);
    document.dispatchEvent(new Event('visibilitychange'));
    fixture.detectChanges();
    send('result');
    send('completed');
    send('result', { outcome: 'lost' });
    vi.advanceTimersByTime(2999);
    expect(finished).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1);
    expect(finished).toHaveBeenCalledExactlyOnceWith({ outcome: 'lost', seconds: 1.5 });
    expect(fixture.componentInstance.showedResult).toBe(true);
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'pause' }),
      origin
    );
    send('completed', { outcome: 'lost' });
    expect(finished).toHaveBeenCalledTimes(1);
  });

  it('handles a result racing a pause and clears the deadline on completion and replay', () => {
    vi.useFakeTimers();
    const { fixture, ticket, send } = setup(true);
    const finished = vi.fn();
    fixture.componentInstance.finished.subscribe(finished);
    ticket.flush(launch);
    send('ready');
    send('started');
    fixture.componentRef.setInput('paused', true);
    fixture.detectChanges();
    send('result');
    vi.advanceTimersByTime(8000);
    expect(finished).not.toHaveBeenCalled();
    send('completed');
    expect(finished).toHaveBeenCalledExactlyOnceWith(round('won'));
    fixture.componentRef.setInput('paused', false);
    fixture.componentInstance.restart();
    fixture.detectChanges();
    send('started');
    vi.advanceTimersByTime(8000);
    expect(finished).toHaveBeenCalledTimes(1);
    send('result', { outcome: 'timeout' });
    vi.advanceTimersByTime(5000);
    expect(finished).toHaveBeenLastCalledWith(round('timeout'));
  });

  it('rejects navigation while previewing without stopping the game', () => {
    const { fixture, ticket, send, child } = setup(true);
    const step = vi.fn();
    fixture.componentInstance.step.subscribe(step);
    ticket.flush({ ...launch, entry: 'project' });
    send('ready');
    send('started');
    for (const direction of ['previous', 'next']) {
      send(direction);
      expect(child.postMessage).toHaveBeenLastCalledWith(
        expect.objectContaining({ event: 'stay' }),
        origin
      );
    }
    expect(step).not.toHaveBeenCalled();
  });

  it('never records a preview win, even if issued a save-capable launch', () => {
    const { fixture, ticket, send, child } = setup(true);
    ticket.flush(launch);
    send('ready');
    send('completed', { outcome: 'lost' });
    fixture.componentInstance.restart();
    expect(child.postMessage).toHaveBeenLastCalledWith(
      expect.objectContaining({ event: 'restart' }),
      origin
    );
    send('completed');
  });

  it('refuses unsafe launch URLs, tears down the frame, and retries with a fresh ticket', () => {
    const { fixture, ticket, child, http, iframe } = setup();
    ticket.flush({ ...launch, contentOrigin: location.origin });
    fixture.detectChanges();
    expect(child.location.replace).not.toHaveBeenCalled();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('iframe')).toBeNull();
    el.querySelector('button')!.click();
    fixture.detectChanges();
    expect(el.querySelector('iframe')).not.toBe(iframe);
    http.expectOne(path + '/launch').flush(null, { status: 404, statusText: 'Not found' });
    fixture.detectChanges();
    expect(el.textContent).toContain('Try again');
  });

  describe('with a game that was started ahead', () => {
    function takeOver(received: string[]) {
      const session = setup();
      const ahead = {
        frame: session.iframe,
        launch: { ...launch, expiresAt: '' },
        url: new URL(launch.embedUrl),
        promoted: true,
        bytes: null,
        received: received.map((event) => ({ event })),
      };
      session.ticket.flush(launch);
      const launches = vi
        .spyOn(TestBed.inject(PreviewLaunchService), 'launch')
        .mockReturnValueOnce(of(ahead));
      session.fixture.componentRef.setInput('previewId', 'comet');
      session.fixture.detectChanges();
      return { ...session, launches };
    }

    it('shows it at once and lets it play', () => {
      vi.useFakeTimers();
      const { fixture, iframe, child, send, launches } = takeOver([
        'ready',
        'started',
        'audioState',
      ]);
      expect(fixture.nativeElement.querySelector('[role="status"]')).toBeNull();
      expect(iframe.className).not.toContain('opacity-0');
      expect(child.postMessage.mock.calls.slice(-2).map(([message]) => message.event)).toEqual([
        'mute',
        'resume',
      ]);
      send('audioState');
      vi.advanceTimersByTime(10000);
      fixture.detectChanges();
      expect(launches).toHaveBeenCalledTimes(1);
    });

    it('launches it anew when it no longer answers', () => {
      vi.useFakeTimers();
      const { fixture, http, launches } = takeOver(['ready', 'started', 'audioState']);
      vi.advanceTimersByTime(3000);
      fixture.detectChanges();
      expect(launches).toHaveBeenCalledTimes(2);
      http.expectOne('/api/works/game/previews/comet/launch');
    });

    it('goes on with one that is still loading', () => {
      const { child, fixture, send } = takeOver([]);
      expect(child.postMessage).toHaveBeenLastCalledWith(
        expect.objectContaining({ event: 'initialize' }),
        origin
      );
      send('ready');
      fixture.detectChanges();
      expect(child.postMessage).toHaveBeenLastCalledWith(
        expect.objectContaining({ event: 'resume' }),
        origin
      );
    });
  });
});
