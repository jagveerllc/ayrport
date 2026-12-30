import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { AUTOSAVE, AutosaveStore, type SaveWrite } from './autosave-store';
import { firstValueFrom, timeout } from 'rxjs';
import { inlineErrors } from '@jagveerllc/platform/http';
import {
  BridgeRefusal,
  GameServicesBridge,
  SERVICE_FIELDS,
  callDeadline,
  servicePayloadError,
} from './game-services-bridge';

const PROTOCOL = 'ayrport.bridge';
const VERSION = 2;
const MAX_MESSAGE_LENGTH = 1_200_000;
const MAX_SAVE_BYTES = 1_048_576;
const MAX_PENDING = 32;
const SLOT = /^[A-Za-z0-9_-]{1,64}$/;
const ID = /^[A-Za-z0-9_-]{1,64}$/;
const NONCE = /^[A-Za-z0-9_-]{16,128}$/;
/** The server's room limits (GameRooms); BridgeCapabilitiesTests keeps this copy equal. */
const MULTIPLAYER = {
  durableMessages: true,
  realtime: true,
  maxPlayers: 8,
  messageBytes: 2048,
  eventsPerSecond: 20,
};
const METHODS = new Set(['loadSave', 'save', 'listSlots', 'deleteSave', 'capabilities']);

export interface LaunchResponse {
  embedUrl: string;
  contentOrigin: string;
  bridgeNonce: string;
  expiresAt: string;
  canSave: boolean;
}

interface BridgeRequest {
  protocol: string;
  version: typeof VERSION;
  type: 'request';
  id: string;
  method: string;
  payload: Record<string, unknown>;
  nonce: string;
}

/**
 * What the game reports about its start through `Ayrport.game`: loading progress from 0 to 1, and that it
 * can be played. The bridge passes progress on only while it goes up and before ready, and ready only once, whatever
 * the game sends.
 */
export interface GameLifecycle {
  redeemed?(): void;
  /** Only the host observes storage, including completion after IndexedDB commits or the API replies. */
  saveStarted?(slot: string, method: string, local: boolean): (result: SaveOutcome) => void;
  /** Continuing a sample may test a new path while the real bookmark stays protected. */
  allowStoryWrite?(slot: string, method: string, expectedRevision: unknown): Promise<boolean>;
  loadingProgress?(fraction: number): void;
  /** An isolated story reader can opt into the host's playback speed control before ready. */
  storySpeedSupported?(): void;
  ready?(): void;
  /** A script of the game failed at a place in its files. The text of the error stays in the game. */
  failed?(error: { type: string; file: string; line: number; column: number }): void;
  /** The game unlocked one of its achievements for the player, for the first time (the server's answer says so). */
  achievementUnlocked?(achievement: { id: string; name: string }): void;
  /** The room of the invitation link the player opened, or null. */
  invitation?(): string | null;
  /** Shows the player a link into this room. False while the page shows something else. */
  inviteToRoom?(roomId: string): boolean;
}

export type SaveOutcome = { code: string } | { updatedAt: string; revision: string } | null;

type LifecycleSignal =
  | { event: 'loading'; progress: number }
  | { event: 'storySpeed' }
  | { event: 'ready' }
  | { event: 'error'; error: { type: string; file: string; line: number; column: number } }
  | { event: 'gameletWon'; slug: string };

/** A line or a column that fits the API's number. */
const isPlace = (value: unknown): value is number =>
  Number.isInteger(value) && (value as number) >= 0 && (value as number) <= 2_000_000_000;

/** A lifecycle signal from the game frame (fire and forget, never answered), or null for anything else. */
export function parseLifecycle(value: unknown, nonce: string): LifecycleSignal | null {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return null;
  const message = value as Record<string, unknown>;
  if (
    message['protocol'] !== PROTOCOL ||
    message['version'] !== VERSION ||
    message['type'] !== 'lifecycle' ||
    message['nonce'] !== nonce
  )
    return null;
  const keys = Object.keys(message).sort().join(',');
  if (
    (message['event'] === 'ready' || message['event'] === 'storySpeed') &&
    keys === 'event,nonce,protocol,type,version'
  )
    return { event: message['event'] };
  const { errorType: type, file, line, column } = message;
  if (
    message['event'] === 'error' &&
    keys === 'column,errorType,event,file,line,nonce,protocol,type,version' &&
    typeof type === 'string' &&
    type.length <= 40 &&
    typeof file === 'string' &&
    file.length >= 1 &&
    file.length <= 240 &&
    isPlace(line) &&
    isPlace(column)
  )
    return { event: 'error', error: { type, file, line, column } };
  const slug = message['slug'];
  if (
    message['event'] === 'gameletWon' &&
    keys === 'event,nonce,protocol,slug,type,version' &&
    typeof slug === 'string' &&
    slug.length <= 64 &&
    /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug)
  )
    return { event: 'gameletWon', slug };
  const progress = message['progress'];
  if (
    message['event'] === 'loading' &&
    keys === 'event,nonce,progress,protocol,type,version' &&
    typeof progress === 'number' &&
    Number.isFinite(progress) &&
    progress >= 0 &&
    progress <= 1
  )
    return { event: 'loading', progress };
  return null;
}

/** The launch's ID: the 32 hex digits of its origin's `g-l` label (`g-l<id>.<GameDelivery:RootDomain>`). */
export function launchIdOf(launch: LaunchResponse): string | null {
  const label = /^g-l([0-9a-f]{32})\./.exec(new URL(launch.contentOrigin).hostname)?.[1];
  return label
    ? `${label.slice(0, 8)}-${label.slice(8, 12)}-${label.slice(12, 16)}-${label.slice(16, 20)}-${label.slice(20)}`
    : null;
}

export function prepareEmbedUrl(launch: LaunchResponse, appOrigin: string): URL {
  const origin = new URL(launch.contentOrigin);
  const localContentHost =
    ['localhost', '127.0.0.1', '[::1]'].includes(origin.hostname) ||
    origin.hostname.endsWith('.localhost');
  if (
    origin.origin !== launch.contentOrigin ||
    origin.origin === appOrigin ||
    (origin.protocol !== 'https:' && !(origin.protocol === 'http:' && localContentHost))
  ) {
    throw new Error('The game content origin is invalid.');
  }
  if (!NONCE.test(launch.bridgeNonce)) throw new Error('The game launch nonce is invalid.');
  const url = new URL(launch.embedUrl);
  if (url.origin !== origin.origin) throw new Error('The game URL has the wrong origin.');
  const fragment = new URLSearchParams(url.hash.slice(1));
  if (!fragment.get('ticket')) throw new Error('The game launch ticket is missing.');
  if (fragment.has('ayrport_origin') || fragment.has('ayrport_nonce'))
    throw new Error('The game URL contains unexpected bridge settings.');
  fragment.set('ayrport_origin', appOrigin);
  fragment.set('ayrport_nonce', launch.bridgeNonce);
  url.hash = fragment.toString();
  return url;
}

const invalid = (message: string): BridgeRefusal => ({ code: 'invalid-request', message });

/**
 * A request from the game frame, or why it is refused: `too-large`, `unsupported-method`, the service method's own
 * code (`invalid-score`, `invalid-board`, `invalid-message`, ...) or `invalid-request`.
 */
export function parseRequest(value: unknown): BridgeRequest | BridgeRefusal {
  if (!value || typeof value !== 'object') return invalid('Check the request.');
  let size: number;
  try {
    size = JSON.stringify(value).length;
  } catch {
    return invalid('The request must be JSON.');
  }
  const request = value as Partial<BridgeRequest>;
  if (size > MAX_MESSAGE_LENGTH)
    return {
      code: 'too-large',
      message: request.method === 'save' ? 'The save is too large.' : 'The request is too large.',
    };
  if (
    request.protocol !== PROTOCOL ||
    request.version !== VERSION ||
    request.type !== 'request' ||
    typeof request.id !== 'string' ||
    !ID.test(request.id) ||
    typeof request.nonce !== 'string'
  )
    return invalid('Check the request.');
  const service = Object.hasOwn(SERVICE_FIELDS, request.method ?? '');
  if (typeof request.method !== 'string' || (!METHODS.has(request.method) && !service))
    return { code: 'unsupported-method', message: 'Unsupported method.' };
  if (!request.payload || typeof request.payload !== 'object' || Array.isArray(request.payload))
    return invalid('The payload must be an object.');
  const payload = request.payload;
  if (service) return servicePayloadError(request.method, payload) ?? (request as BridgeRequest);
  const allowed =
    request.method === 'save'
      ? ['slot', 'data', 'expectedRevision', 'requestKey']
      : request.method === 'deleteSave'
        ? ['slot', 'expectedRevision']
        : request.method === 'loadSave'
          ? ['slot']
          : [];
  if (Object.keys(payload).some((key) => !allowed.includes(key)))
    return invalid('Unexpected request fields.');
  if (
    request.method !== 'capabilities' &&
    request.method !== 'listSlots' &&
    (typeof payload['slot'] !== 'string' || !SLOT.test(payload['slot']))
  )
    return invalid('Invalid save slot.');
  if (request.method === 'save') {
    const check = invalid('Check the save request.');
    if (!('data' in payload) || payload['data'] === undefined) return check;
    try {
      const json = JSON.stringify(payload['data']);
      if (!json) return check;
      if (new TextEncoder().encode(json).length > MAX_SAVE_BYTES)
        return { code: 'too-large', message: 'The save is too large.' };
    } catch {
      return check;
    }
    if (payload['expectedRevision'] !== null && typeof payload['expectedRevision'] !== 'string')
      return check;
    if (
      payload['requestKey'] !== undefined &&
      (typeof payload['requestKey'] !== 'string' || payload['requestKey'].length > 128)
    )
      return check;
  }
  if (
    request.method === 'deleteSave' &&
    (typeof payload['expectedRevision'] !== 'string' || !payload['expectedRevision'])
  )
    return invalid('Check the expected revision.');
  return request as BridgeRequest;
}

export function saveError(error: unknown): { code: string; message: string } {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 409 && error.error?.code === 'save-limit')
      return {
        code: 'quota-exceeded',
        message: 'There is no room for another save. Delete one first.',
      };
    if (error.status === 409 && error.error?.code === 'request-key-reused')
      return { code: 'request-key-reused', message: 'Use a new request key for a changed save.' };
    if (error.status === 409 && error.error?.code === 'save-write-conflict')
      return { code: 'unavailable', message: 'Saving is busy. Retry the same request.' };
    if (error.status === 400 || error.status === 428)
      return { code: 'invalid-request', message: 'Check the save data and expected revision.' };
    if (error.status === 412)
      return { code: 'conflict', message: 'The save changed on another device.' };
    if (error.status === 401)
      return { code: 'sign-in-required', message: 'Sign in to save this game.' };
    if (error.status === 403)
      return { code: 'forbidden', message: 'Saving is unavailable for this launch.' };
    if (error.status === 413) return { code: 'too-large', message: 'This save is too large.' };
    if (error.status === 429) return { code: 'rate-limited', message: 'Wait before saving again.' };
  }
  return { code: 'unavailable', message: 'Cloud saves are unavailable right now.' };
}

/** Nobody answered a write, or the answer was to try it again later: the same write can still go through. */
const undecided = (error: unknown): boolean =>
  !(error instanceof HttpErrorResponse) ||
  [0, 408, 429, 502, 503, 504].includes(error.status) ||
  error.error?.code === 'save-write-conflict';

/** A game frame can request only its own game's services. The app owns authentication. */
export class PlayerBridge {
  private active = true;
  private pending = 0;
  private services: GameServicesBridge | null = null;
  private readonly listener = (event: MessageEvent) => void this.receive(event);
  private progress = -1;
  private gameReady = false;
  private readonly wins = new Set<string>();
  // A preview can exercise the autosave API without ever opening a real device or account slot.
  private temporary: {
    data: unknown;
    revision: string;
    updatedAt: string;
    requestKey: unknown;
    expected: unknown;
  } | null = null;
  private previewRevision = 0;
  private redeemed = false;
  private checkedPending = false;
  private replayUndecided = false;

  constructor(
    private readonly frame: HTMLIFrameElement,
    private readonly appWindow: Window,
    private readonly http: HttpClient,
    private readonly gameId: string,
    private readonly launch: LaunchResponse,
    private readonly sameSession: () => boolean,
    private readonly preview = false,
    private readonly lifecycle: GameLifecycle = {},
    private readonly storage?: AutosaveStore,
    private readonly story = false
  ) {
    appWindow.addEventListener('message', this.listener);
  }

  dispose(): void {
    if (!this.active) return;
    if (this.story) this.storyControl('dispose');
    this.temporary = null;
    this.send({ type: 'invalidate' });
    this.services?.dispose();
    this.active = false;
    this.appWindow.removeEventListener('message', this.listener);
  }

  storyControl(
    command: 'pause' | 'resume' | 'listen' | 'restart' | 'dispose' | { type: 'speed'; rate: number }
  ): void {
    if (!this.active || !this.story) return;
    const data = typeof command === 'string' ? { type: command } : command;
    this.send({ type: 'event', event: 'story.control', data });
  }

  private send(body: Record<string, unknown>): void {
    this.frame.contentWindow?.postMessage(
      {
        protocol: PROTOCOL,
        version: VERSION,
        nonce: this.launch.bridgeNonce,
        ...body,
      },
      this.launch.contentOrigin
    );
  }

  private receive(event: MessageEvent): void {
    if (
      !this.active ||
      !this.frame.contentWindow ||
      event.source !== this.frame.contentWindow ||
      event.origin !== this.launch.contentOrigin
    )
      return;
    if (event.data?.type === 'ayrport.redeemed.v1') {
      if (
        !this.preview &&
        !this.redeemed &&
        this.sameSession() &&
        event.data.nonce === this.launch.bridgeNonce &&
        Object.keys(event.data).length === 2
      ) {
        this.redeemed = true;
        this.lifecycle.redeemed?.();
      }
      return;
    }
    const signal = parseLifecycle(event.data, this.launch.bridgeNonce);
    if (signal) {
      this.signal(signal);
      return;
    }
    const message = event.data as Partial<BridgeRequest> | null;
    if (message?.nonce !== this.launch.bridgeNonce) return;
    const request = parseRequest(message);
    if ('code' in request) {
      // Only reply to an authenticated envelope with a safe correlation ID; the game gets the reason at once
      // rather than waiting for its own timeout.
      if (
        message.protocol === PROTOCOL &&
        message.type === 'request' &&
        message.version === VERSION &&
        typeof message.id === 'string' &&
        ID.test(message.id)
      ) {
        this.refusedWrite(message, request.code);
        this.send({ type: 'response', id: message.id, ok: false, error: request });
      }
      return;
    }
    if (this.pending >= MAX_PENDING) {
      this.refusedWrite(request, 'busy');
      this.send({
        type: 'response',
        id: request.id,
        ok: false,
        error: { code: 'busy', message: 'Too many game requests.' },
      });
      return;
    }
    this.pending++;
    void this.respond(request).finally(() => this.pending--);
  }

  private refusedWrite(message: Partial<BridgeRequest>, code: string): void {
    const slot = message.payload?.['slot'];
    if (message.method !== 'save' || typeof slot !== 'string' || !SLOT.test(slot)) return;
    const local = slot === AUTOSAVE && !!this.guestStorage;
    if (local || this.launch.canSave) this.lifecycle.saveStarted?.(slot, 'save', local)({ code });
  }

  private signal(signal: LifecycleSignal): void {
    if (signal.event === 'gameletWon') {
      if (!this.story) this.recordWin(signal.slug);
      return;
    }
    if (signal.event === 'error') {
      this.lifecycle.failed?.(signal.error);
      return;
    }
    if (this.gameReady) return;
    if (signal.event === 'storySpeed') {
      if (this.story && this.sameSession()) this.lifecycle.storySpeedSupported?.();
    } else if (signal.event === 'ready') {
      this.gameReady = true;
      this.lifecycle.ready?.();
    } else if (signal.progress > this.progress) {
      this.progress = signal.progress;
      this.lifecycle.loadingProgress?.(signal.progress);
    }
  }

  // A normal game can report its own challenges. Neither a publication ID nor
  // an achievement is accepted from content. The server resolves the slug in
  // the exact release authorized for this player and launch.
  private recordWin(slug: string): void {
    if (
      this.preview ||
      !this.launch.canSave ||
      !this.sameSession() ||
      this.pending >= MAX_PENDING ||
      this.wins.has(slug) ||
      this.wins.size >= 20
    )
      return;
    const launchId = launchIdOf(this.launch);
    if (!launchId) return;
    const path = `/api/games/${encodeURIComponent(this.gameId)}/launches/${launchId}/gamelets/${slug}/complete`;
    this.wins.add(slug);
    this.pending++;
    // Fire and forget. A confirmed win can outlive this frame. Its response
    // never reaches a replacement frame or a different signed-in player.
    this.http
      .post<{ completed: boolean }>(
        path,
        { outcome: 'won' },
        { ...inlineErrors(), keepalive: true }
      )
      .pipe(timeout(15000))
      .subscribe({
        next: (result) => {
          this.pending--;
          if (!result?.completed) this.wins.delete(slug);
        },
        error: () => {
          this.pending--;
          this.wins.delete(slug);
        },
      });
  }

  private get guestStorage(): AutosaveStore | undefined {
    return !this.launch.canSave && !this.preview && this.sameSession() && this.storage?.guest
      ? this.storage
      : undefined;
  }

  private storyPreview(request: BridgeRequest) {
    if (request.method === 'capabilities')
      return {
        preview: true,
        canSave: false,
        canAutosaveLocally: true,
        canPreferences: false,
        canSubmitScores: false,
        canMultiplayer: false,
        canAchievements: false,
        maxSlots: 1,
        multiplayer: MULTIPLAYER,
      };
    const { slot, data, requestKey, expectedRevision } = request.payload;
    if (slot !== AUTOSAVE || !['loadSave', 'save', 'deleteSave'].includes(request.method))
      throw { code: 'forbidden', message: 'Preview has one temporary bookmark.' };
    const last = this.temporary;
    if (request.method === 'loadSave')
      return last && { data: last.data, updatedAt: last.updatedAt, revision: last.revision };
    if (request.method === 'save' && requestKey && last?.requestKey === requestKey) {
      if (last.expected !== expectedRevision || JSON.stringify(last.data) !== JSON.stringify(data))
        throw { code: 'request-key-reused', message: 'Retry with identical data.' };
      return { slot, revision: last.revision, updatedAt: last.updatedAt };
    }
    if (expectedRevision !== (last?.revision ?? null))
      throw { code: 'conflict', message: 'Preview bookmark changed.' };
    if (request.method === 'deleteSave') {
      this.temporary = null;
      return { deleted: true };
    }
    const revision = 'preview-' + ++this.previewRevision;
    const updatedAt = new Date().toISOString();
    this.temporary = { data, revision, updatedAt, requestKey, expected: expectedRevision };
    return { slot, revision, updatedAt };
  }

  private async respond(request: BridgeRequest): Promise<void> {
    const initialSession = this.sameSession();
    const isSlot = ['save', 'loadSave', 'deleteSave'].includes(request.method);
    const slot = request.payload['slot'] as string;
    const device = isSlot && slot === AUTOSAVE ? this.guestStorage : undefined;
    // A guest's settings stay in this browser, beside the guest autosave. A reader has none.
    const settings =
      !this.story && ['loadPreferences', 'updatePreferences'].includes(request.method)
        ? this.guestStorage
        : undefined;
    // Enforce consent in the host. A custom package can omit the reference reader's UI,
    // request a deletion, or send another write while the first decision is pending.
    if (
      this.story &&
      !this.preview &&
      this.lifecycle.allowStoryWrite &&
      (request.method === 'save' || request.method === 'deleteSave')
    ) {
      if (!initialSession) return;
      const accepted = await this.lifecycle.allowStoryWrite(
        slot,
        request.method,
        request.payload['expectedRevision']
      );
      if (!this.active || !this.sameSession()) return;
      if (!accepted) {
        this.send({
          type: 'response',
          id: request.id,
          ok: false,
          error: { code: 'forbidden', message: 'Your existing bookmark is protected.' },
        });
        return;
      }
    }
    const finish =
      isSlot && (this.launch.canSave || device)
        ? this.lifecycle.saveStarted?.(slot, request.method, !!device)
        : undefined;
    try {
      if (this.story && this.preview) {
        if (initialSession)
          this.send({
            type: 'response',
            id: request.id,
            ok: true,
            result: this.storyPreview(request),
          });
        return;
      }
      if (this.story && Object.hasOwn(SERVICE_FIELDS, request.method))
        throw { code: 'forbidden', message: 'Game services are unavailable in the reader.' };
      if (!device && !settings && (!this.launch.canSave || !this.sameSession())) {
        if (request.method !== 'capabilities')
          throw { code: 'sign-in-required', message: 'Sign in to use game services.' };
      }
      const result = device
        ? await device.guestRequest(request.method, request.payload)
        : settings
          ? await settings.guestPreferences(
              request.payload['patch'] as Record<string, unknown> | undefined
            )
          : await this.execute(request);
      if (!this.active || this.sameSession() !== initialSession) return;
      if (finish) {
        const saved = result as { updatedAt?: string; revision?: string } | null;
        finish(
          saved?.updatedAt && saved.revision
            ? { updatedAt: saved.updatedAt, revision: saved.revision }
            : null
        );
      }
      if (this.active && (this.sameSession() || request.method === 'capabilities'))
        this.send({ type: 'response', id: request.id, ok: true, result });
    } catch (error) {
      if (!this.active || this.sameSession() !== initialSession) return;
      const safe =
        error &&
        typeof error === 'object' &&
        'code' in error &&
        typeof error.code === 'string' &&
        'message' in error
          ? error
          : Object.hasOwn(SERVICE_FIELDS, request.method)
            ? error instanceof HttpErrorResponse
              ? {
                  code:
                    error.error?.code ?? (error.status === 429 ? 'rate-limited' : 'unavailable'),
                  message: error.error?.detail ?? 'Game services are unavailable.',
                }
              : { code: 'unavailable', message: 'Game services are unavailable.' }
            : device
              ? { code: 'unavailable', message: 'Device storage is unavailable.' }
              : saveError(error);
      finish?.({ code: String(safe.code) });
      if (this.active) this.send({ type: 'response', id: request.id, ok: false, error: safe });
    }
  }

  /** Tells the page about a first unlock, by the name the server answered (never one the game chose). */
  private noticeUnlock(result: unknown): void {
    if (!this.active || !result || typeof result !== 'object') return;
    const unlock = result as Record<string, unknown>;
    if (
      unlock['newlyUnlocked'] === true &&
      typeof unlock['id'] === 'string' &&
      typeof unlock['name'] === 'string'
    )
      this.lifecycle.achievementUnlocked?.({ id: unlock['id'], name: unlock['name'] });
  }

  private async execute(request: BridgeRequest): Promise<unknown> {
    if (request.method === 'capabilities') {
      const enabled = this.launch.canSave && this.sameSession();
      const guest = !!(await this.guestStorage?.available());
      return {
        canSave: enabled,
        canAutosaveLocally: guest,
        canPreferences: enabled && !this.story,
        canPreferencesLocally: guest && !this.story,
        canSubmitScores: enabled && !this.story,
        canMultiplayer: enabled && !this.story,
        canAchievements: enabled && !this.story,
        maxSlots: 10,
        multiplayer: MULTIPLAYER,
      };
    }
    if (request.method === 'getInvitation') {
      const roomId = this.lifecycle.invitation?.();
      return roomId ? { roomId } : null;
    }
    if (request.method === 'inviteToRoom') {
      if (!this.lifecycle.inviteToRoom?.(request.payload['roomId'] as string))
        throw { code: 'busy', message: 'The player has something else open.' };
      return { opened: true };
    }
    if (Object.hasOwn(SERVICE_FIELDS, request.method)) {
      this.services ??= new GameServicesBridge(
        this.http,
        this.gameId,
        this.preview,
        this.appWindow.location.origin,
        (event, data) => {
          if (this.active) this.send({ type: 'event', event, data });
        },
        MULTIPLAYER.eventsPerSecond
      );
      const result = await this.services.execute(request.method, request.payload);
      if (request.method === 'unlockAchievement') this.noticeUnlock(result);
      return result;
    }
    const base = `/api/games/${encodeURIComponent(this.gameId)}/saves`;
    const query = this.preview ? '?preview=true' : '';
    const context = inlineErrors().context;
    const deadline = callDeadline();
    const slot = request.payload['slot'] as string;
    const url = `${base}/${encodeURIComponent(slot)}${query}`;
    if (request.method === 'listSlots')
      return firstValueFrom(
        this.http.get<unknown>(`${base}${query}`, { context }).pipe(timeout({ first: deadline }))
      );
    const autosave = slot === AUTOSAVE && !this.storage?.guest ? this.storage : undefined;
    if (request.method === 'loadSave') {
      const save = await this.readSlot(url, deadline);
      // Retry just the interrupted autosave on the first load. Read access and the exact
      // revision come from the server first. A newer save or a deletion always wins.
      if (autosave && !this.checkedPending && !this.lifecycle.allowStoryWrite) {
        const pending = await autosave.pending();
        this.checkSession();
        if (pending) {
          if (!save?.revision || save.revision !== pending.expectedRevision) {
            await autosave.forget(pending.revision);
          } else {
            try {
              await this.writeSlot(
                url,
                {
                  expectedRevision: pending.expectedRevision,
                  requestKey: pending.requestKey,
                  data: JSON.parse(pending.json),
                },
                deadline,
                autosave,
                pending.revision
              );
            } catch (error) {
              this.checkSession();
              // Without an answer the game may ask again, and gets the newer progress then. It asks in vain only
              // once: the save that was read is safe, and the interrupted write stays for the next launch.
              if (undecided(error)) {
                if (!this.replayUndecided) {
                  this.replayUndecided = true;
                  throw error;
                }
                return save;
              }
              this.checkedPending = true;
              // The server refuses this write for good, and writeSlot forgot it.
              if ((error as HttpErrorResponse).status !== 412) return save;
              // A concurrent update or deletion beat recovery. Load the current slot,
              // just as if that change had been visible at the first GET.
            }
            // Replayed responses can name an older revision. Deliver only the current server value.
            this.checkSession();
            this.checkedPending = true;
            return this.readSlot(url, deadline);
          }
        }
        // Only a completed check consumes this launch's retry. A PUT without an answer leaves
        // the original pending update eligible when the game retries loadSave.
        this.checkedPending = true;
      }
      return save;
    }
    if (request.method === 'save') {
      const write: SaveWrite = {
        data: request.payload['data'],
        requestKey: request.payload['requestKey'] as string | undefined,
        expectedRevision: request.payload['expectedRevision'] as string | null,
      };
      const attempt = autosave && write.expectedRevision ? await autosave.stage(write) : undefined;
      return this.writeSlot(url, write, deadline, autosave, attempt);
    }
    const headers = new HttpHeaders({ 'If-Match': request.payload['expectedRevision'] as string });
    await firstValueFrom(
      this.http.delete(url, { headers, context }).pipe(timeout({ first: deadline }))
    );
    if (slot === AUTOSAVE) await this.storage?.forgetGame();
    return { deleted: true };
  }

  private checkSession(): void {
    if (!this.active || !this.sameSession())
      throw { code: 'session-ended', message: 'Game session ended.' };
  }

  private async readSlot(url: string, deadline: Date) {
    const context = inlineErrors().context;
    try {
      return await firstValueFrom(
        this.http.get<{ revision: string }>(url, { context }).pipe(timeout({ first: deadline }))
      );
    } catch (error) {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 404 &&
        error.error?.code === 'save-not-found'
      )
        return null;
      throw error;
    }
  }

  private async writeSlot(
    url: string,
    write: SaveWrite,
    deadline: Date,
    store?: AutosaveStore,
    attempt?: string
  ) {
    this.checkSession();
    const headers = new HttpHeaders(
      write.expectedRevision === null
        ? { 'If-None-Match': '*' }
        : { 'If-Match': write.expectedRevision }
    );
    const context = inlineErrors().context;
    const body = { data: write.data, requestKey: write.requestKey || undefined };
    // Fetch shares a 64 KiB keepalive budget across the page. Large saves need regular requests.
    const keepalive = new TextEncoder().encode(JSON.stringify(body)).byteLength <= 48 * 1024;
    try {
      const result = await firstValueFrom(
        this.http.put(url, body, { headers, context, keepalive }).pipe(timeout({ first: deadline }))
      );
      if (attempt) await store?.forget(attempt);
      return result;
    } catch (error) {
      if (attempt && !undecided(error)) await store?.forget(attempt);
      throw error;
    }
  }
}
