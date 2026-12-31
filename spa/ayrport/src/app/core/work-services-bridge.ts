import { HttpClient } from '@angular/common/http';
import { firstValueFrom, timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';

export const SERVICE_FIELDS: Record<string, string[]> = {
  getPlayer: [],
  loadPreferences: [],
  updatePreferences: ['patch'],
  submitScore: ['board', 'score'],
  leaderboard: ['board'],
  myScore: ['board'],
  unlockAchievement: ['achievement'],
  listAchievements: [],
  createRoom: [],
  joinRoom: ['roomId'],
  readRoom: ['roomId', 'after'],
  sendMessage: ['roomId', 'requestId', 'data'],
  leaveRoom: ['roomId'],
  getInvitation: [],
  inviteToRoom: ['roomId'],
  realtimeConnect: ['roomId'],
  realtimeSend: ['data'],
  realtimeDisconnect: [],
};
export const ROOM = /^[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12}$/;
const KEY = /^[A-Za-z0-9_-]{1,32}$/;

/** Why the bridge refused a request, answered to the work with the code the server would use. */
export interface BridgeRefusal {
  code: string;
  message: string;
}

const refuse = (code: string, message: string): BridgeRefusal => ({ code, message });
const text = (value: unknown, max: number): value is string =>
  typeof value === 'string' && value.length >= 1 && value.length <= max;

export const invalidPreferences = () =>
  refuse(
    'invalid-preferences',
    'Preferences must have at most 32 named scalar settings and fit within 4 KiB.'
  );

/** The size limits of a patch and of the settings it leaves (`WorkPreferences`). */
export const withinPreferenceLimits = (settings: object): boolean =>
  Object.keys(settings).length <= 32 &&
  new TextEncoder().encode(JSON.stringify(settings)).length <= 4096;

/**
 * Checks a work-service payload as the server does (`WorkServiceMethods`), in the same order and with the same
 * codes, so a work gets the same answer wherever its mistake is caught. Null when the payload is valid.
 */
export function servicePayloadError(
  method: string,
  payload: Record<string, unknown>
): BridgeRefusal | null {
  const fields = SERVICE_FIELDS[method];
  if (!fields) return refuse('unsupported-method', 'Unsupported service method.');
  if (Object.keys(payload).some((key) => !fields.includes(key)))
    return refuse('invalid-request', 'Unexpected request fields.');
  if (method === 'updatePreferences') {
    const invalid = invalidPreferences();
    const patch = payload['patch'];
    if (!patch || typeof patch !== 'object' || Array.isArray(patch)) return invalid;
    if (!withinPreferenceLimits(patch)) return invalid;
    for (const [key, value] of Object.entries(patch)) {
      if (
        !/^[A-Za-z][A-Za-z0-9_-]{0,31}$/.test(key) ||
        /[\r\n]/.test(key) ||
        ['constructor', 'prototype'].includes(key)
      )
        return invalid;
      if (!(
        value === null ||
        typeof value === 'boolean' ||
        (typeof value === 'string' && value.length <= 128) ||
        (typeof value === 'number' && Number.isFinite(value))
      ))
        return invalid;
    }
  }
  if (fields.includes('roomId') && !(text(payload['roomId'], 64) && ROOM.test(payload['roomId'])))
    return refuse('invalid-request', 'Invalid roomId.');
  if (fields.includes('board')) {
    if (!text(payload['board'], 32)) return refuse('invalid-request', 'Invalid board.');
    if (!KEY.test(payload['board'])) return refuse('invalid-board', 'Invalid board name.');
  }
  if (method === 'unlockAchievement') {
    if (!text(payload['achievement'], 32)) return refuse('invalid-request', 'Invalid achievement.');
    if (!KEY.test(payload['achievement']))
      return refuse('invalid-achievement', 'Invalid achievement id.');
  }
  if (
    method === 'submitScore' &&
    (!Number.isSafeInteger(payload['score']) || Math.abs(payload['score'] as number) > 1e12)
  )
    return refuse('invalid-score', 'Score must be an integer between -1e12 and 1e12.');
  if (
    method === 'readRoom' &&
    payload['after'] !== undefined &&
    (!Number.isSafeInteger(payload['after']) || (payload['after'] as number) < 0)
  )
    return refuse('invalid-cursor', 'Invalid message cursor.');
  if (
    method === 'sendMessage' &&
    !(text(payload['requestId'], 64) && /^[A-Za-z0-9_-]{1,64}$/.test(payload['requestId']))
  )
    return refuse('invalid-request', 'Invalid requestId.');
  if (fields.includes('data')) {
    const data = payload['data'];
    if (
      !data ||
      typeof data !== 'object' ||
      Array.isArray(data) ||
      new TextEncoder().encode(JSON.stringify(data)).length > 2048
    )
      return refuse('invalid-message', 'Message data must be a JSON object no larger than 2 KiB.');
  }
  return null;
}

export function validServicePayload(method: string, payload: Record<string, unknown>): boolean {
  return servicePayloadError(method, payload) === null;
}

/**
 * The live events one work may send, as the server counts them (`WorkRooms`): `perSecond` over time, and three seconds'
 * worth at once. The server drops what comes above that without a word, so the work hears it here.
 */
export class EventAllowance {
  private left: number;
  private last = performance.now();

  constructor(private readonly perSecond: number) {
    this.left = 3 * perSecond;
  }

  take(): boolean {
    const now = performance.now();
    this.left = Math.min(
      3 * this.perSecond,
      this.left + ((now - this.last) / 1000) * this.perSecond
    );
    this.last = now;
    if (this.left < 1) return false;
    this.left--;
    return true;
  }
}

/** The SDK gives up on a call after 15 seconds. Everything the player does for one call ends before that. */
export const callDeadline = (): Date => new Date(Date.now() + 12_000);

/** Host-owned RPC and socket transport. Credentials and connection tickets never enter work code. */
export class WorkServicesBridge {
  private socket: WebSocket | null = null;
  private timer: ReturnType<typeof setInterval> | null = null;
  private generation = 0;
  private active = true;
  private connecting = false;
  private roomId: string | null = null;
  private allowance: EventAllowance;
  constructor(
    private readonly http: HttpClient,
    private readonly workId: string,
    private readonly preview: boolean,
    private readonly origin: string,
    private readonly emit: (event: string, data: unknown) => void,
    private readonly eventsPerSecond: number
  ) {
    this.allowance = new EventAllowance(eventsPerSecond);
  }

  private rpc(
    method: string,
    payload: Record<string, unknown>,
    deadline = callDeadline()
  ): Promise<unknown> {
    return firstValueFrom(
      this.http
        .post(
          `/api/works/${encodeURIComponent(this.workId)}/services${this.preview ? '?preview=true' : ''}`,
          { method, payload },
          inlineErrors()
        )
        .pipe(timeout({ first: deadline }))
    );
  }
  async execute(method: string, payload: Record<string, unknown>): Promise<unknown> {
    if (!this.active) throw new Error('Session ended');
    if (method === 'realtimeDisconnect') {
      this.disconnect();
      return { disconnected: true };
    }
    if (method === 'realtimeSend') {
      if (
        !this.socket ||
        this.socket.readyState !== WebSocket.OPEN ||
        this.socket.bufferedAmount > 65536
      )
        throw { code: 'not-connected', message: 'Realtime connection is unavailable.' };
      if (!this.allowance.take())
        throw {
          code: 'rate-limited',
          message: `Send at most ${this.eventsPerSecond} live events a second.`,
        };
      this.socket.send(JSON.stringify({ type: 'event', data: payload['data'] }));
      return { sent: true };
    }
    if (method !== 'realtimeConnect') {
      const result = await this.rpc(method, payload);
      if (method === 'leaveRoom' && payload['roomId'] === this.roomId) this.disconnect();
      return result;
    }
    if (this.connecting)
      throw { code: 'busy', message: 'A realtime connection is already opening.' };
    this.disconnect();
    this.connecting = true;
    const generation = this.generation;
    const deadline = callDeadline();
    try {
      const result = (await this.rpc('socketTicket', payload, deadline)) as { ticket: string };
      if (!this.active || generation !== this.generation) throw new Error('Session ended');
      const roomId = payload['roomId'] as string;
      const url = new URL(
        `/api/works/${encodeURIComponent(this.workId)}/rooms/${encodeURIComponent(roomId)}/socket`,
        this.origin
      );
      url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
      const socket = new WebSocket(url);
      this.socket = socket;
      this.roomId = roomId;
      this.allowance = new EventAllowance(this.eventsPerSecond);
      return await new Promise((resolve, reject) => {
        let ready = false;
        const timer = setTimeout(() => {
          socket.close();
          reject(new Error('Connection timed out'));
        }, deadline.getTime() - Date.now());
        socket.onopen = () => socket.send(result.ticket);
        socket.onmessage = (event) => {
          if (
            !this.active ||
            generation !== this.generation ||
            typeof event.data !== 'string' ||
            event.data.length > 16384
          )
            return;
          let message;
          try {
            message = JSON.parse(event.data);
          } catch {
            return;
          }
          if (message.type === 'connected' && !ready) {
            ready = true;
            clearTimeout(timer);
            this.timer = setInterval(() => {
              if (socket.readyState === WebSocket.OPEN) socket.send('{"type":"ping"}');
            }, 20000);
            resolve({ connected: true, roomId });
          } else if (ready && message.type === 'message' && message.roomId === roomId)
            this.emit('multiplayer.message', message);
        };
        socket.onerror = () => {
          clearTimeout(timer);
          socket.close();
          reject(new Error('Realtime connection failed'));
        };
        socket.onclose = () => {
          clearTimeout(timer);
          if (generation === this.generation) {
            if (this.timer) clearInterval(this.timer);
            this.timer = null;
            this.socket = null;
            this.roomId = null;
            // A connection that never opened is reported by the refused call alone.
            if (this.active && ready) this.emit('multiplayer.disconnected', { roomId });
          }
          if (!ready) reject(new Error('Realtime connection closed'));
        };
      });
    } finally {
      this.connecting = false;
    }
  }
  private disconnect(): void {
    this.generation++;
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
    this.socket?.close();
    this.socket = null;
    this.roomId = null;
  }
  dispose(): void {
    this.active = false;
    this.disconnect();
  }
}
