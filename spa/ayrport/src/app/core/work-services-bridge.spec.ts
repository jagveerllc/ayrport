import { HttpClient } from '@angular/common/http';
import { of, Subject } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import { describe, expect, it, vi } from 'vitest';
import { EventAllowance, WorkServicesBridge, validServicePayload } from './work-services-bridge';

describe('game service frame boundary', () => {
  it('accepts only bounded flat preference patches without caller-selected identity', () => {
    expect(validServicePayload('loadPreferences', {})).toBe(true);
    expect(
      validServicePayload('updatePreferences', {
        patch: { musicVolume: 0.4, muted: false, brightness: null },
      })
    ).toBe(true);
    for (const payload of [
      { patch: {}, subject: 'victim' },
      { patch: {}, workId: 'other' },
      {},
      { patch: [] },
      { patch: { musicVolume: Infinity } },
      { patch: { audio: { volume: 0.3 } } },
      { patch: { invalid: [1] } },
      { patch: { label: 'x'.repeat(129) } },
      { patch: { constructor: true } },
      { patch: { prototype: true } },
      { patch: { '../audio': 1 } },
      { patch: { 'audio\n': 1 } },
      { patch: Object.fromEntries(Array.from({ length: 33 }, (_, i) => [`key${i}`, 1])) },
      {
        patch: Object.fromEntries(
          Array.from({ length: 11 }, (_, i) => [`key${i}`, '界'.repeat(128)])
        ),
      },
    ])
      expect(validServicePayload('updatePreferences', payload)).toBe(false);
    expect(validServicePayload('loadPreferences', { subject: 'victim' })).toBe(false);
  });

  it('rejects caller identities, cross-game targets, invalid scores and oversized events', () => {
    expect(validServicePayload('submitScore', { board: 'main', score: 10 })).toBe(true);
    expect(
      validServicePayload('submitScore', { board: 'main', score: 10, subject: 'victim' })
    ).toBe(false);
    expect(validServicePayload('submitScore', { board: 'main', score: 10, workId: 'other' })).toBe(
      false
    );
    expect(validServicePayload('submitScore', { board: '../main', score: 10 })).toBe(false);
    expect(validServicePayload('submitScore', { board: 'main', score: Infinity })).toBe(false);
    expect(validServicePayload('realtimeSend', { data: { text: 'x'.repeat(2049) } })).toBe(false);
    expect(validServicePayload('realtimeConnect', { roomId: '../other' })).toBe(false);
  });
  it('accepts achievement ids only in their own shape', () => {
    expect(validServicePayload('unlockAchievement', { achievement: 'first_win' })).toBe(true);
    expect(validServicePayload('listAchievements', {})).toBe(true);
    for (const achievement of ['', 'x'.repeat(33), '../win', 'a b', 7, null])
      expect(validServicePayload('unlockAchievement', { achievement })).toBe(false);
    expect(validServicePayload('unlockAchievement', {})).toBe(false);
    expect(
      validServicePayload('unlockAchievement', { achievement: 'win', subject: 'victim' })
    ).toBe(false);
    expect(validServicePayload('listAchievements', { subject: 'victim' })).toBe(false);
  });
  it('routes services only to the host-selected game and preview partition', async () => {
    const post = vi.fn(() => of({ score: 8 }));
    const bridge = new WorkServicesBridge(
      { post } as unknown as HttpClient,
      'work-id',
      true,
      'https://app.example',
      () => {},
      20
    );
    await bridge.execute('submitScore', { board: 'main', score: 8 });
    expect(post).toHaveBeenCalledWith(
      '/api/works/work-id/services?preview=true',
      { method: 'submitScore', payload: { board: 'main', score: 8 } },
      inlineErrors()
    );
    await bridge.execute('updatePreferences', { patch: { musicVolume: 0.3 } });
    expect(post).toHaveBeenLastCalledWith(
      '/api/works/work-id/services?preview=true',
      { method: 'updatePreferences', payload: { patch: { musicVolume: 0.3 } } },
      inlineErrors()
    );
    bridge.dispose();
    await expect(bridge.execute('getPlayer', {})).rejects.toThrow();
  });
  it('does not open a socket when a pending ticket arrives after disposal', async () => {
    const ticket = new Subject<unknown>();
    const Socket = vi.fn();
    vi.stubGlobal('WebSocket', Socket);
    const bridge = new WorkServicesBridge(
      { post: () => ticket } as unknown as HttpClient,
      'work-id',
      false,
      'https://app.example',
      () => {},
      20
    );
    const connecting = bridge.execute('realtimeConnect', { roomId: 'room-id' });
    bridge.dispose();
    ticket.next({ ticket: 'secret' });
    await expect(connecting).rejects.toThrow('Session ended');
    expect(Socket).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });
  it('reports a live connection that never opened once, within the time the SDK waits', async () => {
    vi.useFakeTimers();
    const sockets: FakeSocket[] = [];
    class FakeSocket {
      onclose?: () => void;
      onmessage?: (event: { data: string }) => void;
      constructor() {
        sockets.push(this);
      }
      send = vi.fn();
      close = vi.fn(() => this.onclose?.());
    }
    vi.stubGlobal('WebSocket', FakeSocket);
    const emit = vi.fn();
    const ticket = new Subject<unknown>();
    const bridge = new WorkServicesBridge(
      { post: () => ticket } as unknown as HttpClient,
      'work-id',
      false,
      'https://app.example',
      emit,
      20
    );
    const connect = () => bridge.execute('realtimeConnect', { roomId: 'room-id' });
    const slow = connect();
    const refused = expect(slow).rejects.toThrow('Realtime connection closed');
    await vi.advanceTimersByTimeAsync(9000);
    ticket.next({ ticket: 'secret' });
    await vi.advanceTimersByTimeAsync(3000);
    await refused;
    expect(emit).not.toHaveBeenCalled();

    const opened = connect();
    ticket.next({ ticket: 'secret' });
    await vi.advanceTimersByTimeAsync(0);
    sockets[1].onmessage!({ data: '{"type":"connected"}' });
    await expect(opened).resolves.toEqual({ connected: true, roomId: 'room-id' });
    sockets[1].close();
    expect(emit).toHaveBeenCalledExactlyOnceWith('multiplayer.disconnected', { roomId: 'room-id' });
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });
});

describe('live events', () => {
  it('lets three seconds of events through at once, then the rate over time', () => {
    vi.useFakeTimers();
    const allowance = new EventAllowance(20);
    const sent = (tries: number) => Array.from({ length: tries }, () => allowance.take());
    expect(sent(61)).toEqual([...Array(60).fill(true), false]);
    vi.advanceTimersByTime(500);
    expect(sent(11).filter(Boolean)).toHaveLength(10);
    // Twenty a second for as long as the work likes.
    vi.advanceTimersByTime(3000);
    for (let i = 0; i < 400; i++) {
      vi.advanceTimersByTime(50);
      expect(allowance.take()).toBe(true);
    }
    vi.useRealTimers();
  });

  it('tells the game that it sends too many', async () => {
    const socket = { readyState: 1, bufferedAmount: 0, send: vi.fn(), close: vi.fn() };
    const bridge = new WorkServicesBridge(
      {} as HttpClient,
      'work-id',
      false,
      'https://app.example',
      () => {},
      1
    );
    Object.assign(bridge, { socket });
    const send = () => bridge.execute('realtimeSend', { data: { x: 1 } });
    for (let i = 0; i < 3; i++) await expect(send()).resolves.toEqual({ sent: true });
    await expect(send()).rejects.toMatchObject({ code: 'rate-limited' });
    expect(socket.send).toHaveBeenCalledTimes(3);
    bridge.dispose();
  });
});
