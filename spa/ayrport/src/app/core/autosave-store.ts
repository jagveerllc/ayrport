import { invalidPreferences, withinPreferenceLimits } from './game-services-bridge';

/**
 * The trusted player outlives the game's per-launch origin. One browser-only slot and one set of settings per guest
 * game.
 * Signed-in entries are unconfirmed, revision-guarded writes, never a source of save data for a frame.
 */
export const AUTOSAVE = 'autosave';
const STORE = 'slots';
const MAX_AGE = 7 * 24 * 60 * 60 * 1000;

export interface SaveWrite {
  data: unknown;
  expectedRevision: string | null;
  requestKey?: string;
}

interface Entry {
  json: string;
  expectedRevision: string | null;
  requestKey?: string;
  revision: string;
  updatedAt: string;
  expires?: number;
  /** A guest save this account chose to leave on the device. A newer guest save is offered again. */
  leftBy?: string;
}

/** A game's settings, as `loadPreferences` and `updatePreferences` answer them. */
export interface Preferences {
  data: Record<string, unknown>;
  revision: number;
  updatedAt: string | null;
}

// Only the optional cloud cache has a JS deadline. A busy renderer (e.g. Wasm startup)
// may delay browser callbacks for a healthy device transaction, even after it committed.
type StorageKind = 'device' | 'cache';
function open(factory: IDBFactory, kind: StorageKind): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = factory.open('ayrport.autosave', 1);
    // A blocked upgrade or an unavailable store must never stall a cloud request.
    let expired = false;
    const unavailable = () => {
      expired = true;
      reject(new Error('Browser storage unavailable'));
    };
    const timer = kind === 'cache' ? setTimeout(unavailable, 1500) : undefined;
    request.onblocked = unavailable;
    request.onupgradeneeded = () => {
      request.result.createObjectStore(STORE).createIndex('expires', 'expires');
    };
    request.onerror = () => {
      clearTimeout(timer);
      reject(request.error);
    };
    request.onsuccess = () => {
      clearTimeout(timer);
      if (expired) request.result.close();
      else resolve(request.result);
    };
  });
}

async function transaction<T>(
  factory: IDBFactory,
  kind: StorageKind,
  work: (store: IDBObjectStore, done: (value: T) => void) => void
): Promise<T> {
  const db = await open(factory, kind);
  try {
    return await new Promise<T>((resolve, reject) => {
      const tx = db.transaction(STORE, 'readwrite');
      let value: T;
      const timeout =
        kind === 'cache'
          ? setTimeout(() => {
              try {
                tx.abort();
              } catch {
                // The browser has already committed the transaction.
              }
            }, 2000)
          : undefined;
      tx.oncomplete = () => {
        clearTimeout(timeout);
        resolve(value);
      };
      tx.onabort = () => {
        clearTimeout(timeout);
        reject(tx.error ?? new Error('Browser storage failed'));
      };
      work(tx.objectStore(STORE), (result) => (value = result));
    });
  } finally {
    db.close();
  }
}

function identifier(): string {
  // getRandomValues works on local development hosts too.
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
    b.toString(16).padStart(2, '0')
  ).join('');
}

const conflict = { code: 'conflict', message: 'This save changed in another tab.' };

export class AutosaveStore {
  /** This browser's guest save of a game; null where the browser has no storage. */
  static forGuest(gameId: string): AutosaveStore | null {
    try {
      return window.indexedDB ? new AutosaveStore(window.indexedDB, gameId, null, false) : null;
    } catch {
      return null;
    }
  }

  /** Count only committed guest slots. No save data or account-scoped retries need to be read. */
  static deviceCount(factory: IDBFactory): Promise<number> {
    return transaction(factory, 'device', (store, done) => {
      // Each guest key has the form ['guest', string]. An array sorts after every string.
      const count = store.count(IDBKeyRange.bound(['guest'], ['guest', []]));
      count.onsuccess = () => done(count.result);
    });
  }

  /** Check only titles in the current public catalog. Return timestamps, never guest data. */
  static deviceHistory(
    factory: IDBFactory,
    ids: string[]
  ): Promise<{ id: string; updatedAt: string }[]> {
    return transaction(factory, 'device', (store, done) => {
      const found: { id: string; updatedAt: string }[] = [];
      done(found);
      for (const id of new Set(ids)) {
        const request = store.get(['guest', id]);
        request.onsuccess = () => {
          const item = request.result as Entry | undefined;
          if (item?.revision && item.updatedAt) found.push({ id, updatedAt: item.updatedAt });
        };
      }
    });
  }

  readonly guest: boolean;
  private readonly gameId: string;
  private readonly key: string[];
  private readonly ready: Promise<boolean>;
  private windowStart = Date.now();
  private requests = 0;

  constructor(
    private readonly factory: IDBFactory,
    gameId: string,
    subject: string | null,
    preview: boolean
  ) {
    this.gameId = gameId;
    this.guest = subject === null;
    this.key =
      subject === null
        ? ['guest', gameId]
        : ['pending', subject, gameId, preview ? 'preview' : 'play'];
    this.ready = transaction<boolean>(factory, this.guest ? 'device' : 'cache', (store, done) => {
      // The expiry index contains pending writes only. Never scan players' save data.
      const expired = store.index('expires').openKeyCursor(IDBKeyRange.upperBound(Date.now()));
      expired.onsuccess = () => {
        const cursor = expired.result;
        if (cursor) {
          store.delete(cursor.primaryKey);
          cursor.continue();
        } else done(true);
      };
    }).catch(() => false);
  }

  async available(): Promise<boolean> {
    return this.ready;
  }

  /** Check the last revision and make the change within a single transaction, even across tabs. */
  private async edit<T, E = Entry>(
    change: (current: E | undefined, store: IDBObjectStore) => T,
    key = this.key
  ): Promise<T> {
    if (!(await this.ready)) throw new Error('Browser storage unavailable');
    return transaction<T>(this.factory, this.guest ? 'device' : 'cache', (store, done) => {
      const get = store.get(key);
      get.onsuccess = () => done(change(get.result as E | undefined, store));
    });
  }

  private countRequest(): void {
    const now = Date.now();
    if (now - this.windowStart >= 60_000) {
      this.windowStart = now;
      this.requests = 0;
    }
    if (++this.requests > 120) throw { code: 'rate-limited', message: 'Wait before saving again.' };
  }

  /**
   * A guest's settings for this game, after `patch` when there is one. The rules are the server's (`GamePreferences`):
   * null removes a setting, a patch that changes nothing keeps the revision, and the merged settings keep the limits.
   * The bridge has already checked the patch itself.
   */
  async guestPreferences(patch?: Record<string, unknown>): Promise<Preferences> {
    if (!this.guest) throw new Error('Invalid device settings');
    this.countRequest();
    const key = ['settings', this.gameId];
    const result = await this.edit<Preferences | null, Preferences>((stored, store) => {
      const current = stored ?? { data: {}, revision: 0, updatedAt: null };
      const data = { ...current.data };
      for (const [name, value] of Object.entries(patch ?? {})) {
        if (value === null) delete data[name];
        else data[name] = value;
      }
      const names = Object.keys(data);
      if (
        names.length === Object.keys(current.data).length &&
        names.every((name) => data[name] === current.data[name])
      )
        return current;
      if (!withinPreferenceLimits(data)) return null;
      const next = { data, revision: current.revision + 1, updatedAt: new Date().toISOString() };
      store.put(next, key);
      return next;
    }, key);
    if (!result) throw invalidPreferences();
    return result;
  }

  async guestRequest(method: string, payload: Record<string, unknown>): Promise<unknown> {
    if (
      !this.guest ||
      payload['slot'] !== AUTOSAVE ||
      !['save', 'deleteSave', 'loadSave'].includes(method)
    )
      throw new Error('Invalid device save');
    this.countRequest();
    const key = (payload['requestKey'] as string | undefined)?.trim() || undefined;
    const expected = payload['expectedRevision'] as string | null;
    const json = method === 'save' ? JSON.stringify(payload['data']) : '';
    const result = await this.edit((current, store) => {
      if (method === 'loadSave') return current ?? null;
      if (key && current?.requestKey === key)
        return current.expectedRevision === expected && current.json === json
          ? current
          : { code: 'request-key-reused', message: 'Use a new request key for a changed save.' };
      if (expected !== (current?.revision ?? null)) return conflict;
      if (method === 'deleteSave') {
        store.delete(this.key);
        return null;
      }
      const next: Entry = {
        json,
        requestKey: key,
        expectedRevision: expected,
        revision: '"' + identifier() + '"',
        updatedAt: new Date().toISOString(),
      };
      store.put(next, this.key);
      return next;
    });
    if (!result) return method === 'deleteSave' ? { deleted: true } : null;
    if ('code' in result) throw result;
    return {
      ...(method === 'loadSave' ? { data: JSON.parse(result.json) } : { slot: AUTOSAVE }),
      revision: result.revision,
      updatedAt: result.updatedAt,
      local: true,
    };
  }

  /** A guest's save that `subject` hasn't decided about yet; null when there is none. */
  async offerTo(
    subject: string
  ): Promise<{ data: unknown; revision: string; updatedAt: string } | null> {
    if (!this.guest) return null;
    return this.edit((entry) =>
      entry && entry.leftBy !== subject
        ? { data: JSON.parse(entry.json), revision: entry.revision, updatedAt: entry.updatedAt }
        : null
    );
  }

  /** Remembers that `subject` left this guest save where it is. */
  async leave(subject: string, revision: string): Promise<void> {
    await this.edit((entry, store) => {
      if (this.guest && entry?.revision === revision)
        store.put({ ...entry, leftBy: subject }, this.key);
    });
  }

  /** A cloud write may proceed without browser storage. Only keyed writes can be replayed safely. */
  async stage(write: SaveWrite): Promise<string | undefined> {
    // An interrupted create has no revision to distinguish an empty slot from one deliberately erased.
    if (this.guest || !write.expectedRevision || !write.requestKey?.trim()) return;
    const pending: Entry = {
      json: JSON.stringify(write.data),
      expectedRevision: write.expectedRevision,
      requestKey: write.requestKey,
      revision: identifier(),
      updatedAt: new Date().toISOString(),
      expires: Date.now() + MAX_AGE,
    };
    return this.edit((_, store) => {
      store.put(pending, this.key);
      return pending.revision;
    }).catch(() => undefined);
  }

  async pending(): Promise<Entry | undefined> {
    if (this.guest) return;
    return this.edit((entry) =>
      entry?.expires && entry.expires > Date.now() ? entry : undefined
    ).catch(() => undefined);
  }

  async forgetGame(): Promise<void> {
    if (!this.guest) await forgetAutosaves(this.key[1], this.key[2]);
  }

  async forget(attempt: string): Promise<void> {
    if (this.guest) return;
    await this.edit((entry, store) => {
      if (entry?.revision === attempt) store.delete(this.key);
    }).catch(() => undefined);
  }
}

/** Successful player deletion also cancels any local replay, including preview writes. */
export async function forgetAutosaves(subject: string | null, gameId?: string): Promise<void> {
  if (!subject) return;
  try {
    const key = gameId ? ['pending', subject, gameId] : ['pending', subject];
    await transaction<void>(window.indexedDB, 'cache', (store, done) => {
      store.delete(IDBKeyRange.bound(key, [...key, []]));
      done();
    });
  } catch {
    // Storage may be blocked. There is no local restore path without a fresh cloud read.
  }
}
