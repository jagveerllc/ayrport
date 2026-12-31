import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom, timeout } from 'rxjs';
import {
  RequestError,
  type Save,
  type SaveInfo,
  type Services,
} from '@jagveerllc/ayrport-player/messages';
import { inlineErrors } from '@jagveerllc/platform/http';

/** The server gives up after 10 seconds. */
const PATIENCE = 15_000;
/** Requests that outlive the page share 64 KiB in a browser. */
const OUTLIVES = 48 * 1024;

/** The format's codes that the server answers with. With each of them, nothing has changed. */
const CODES = new Set([
  'invalid',
  'not-found',
  'conflict',
  'too-large',
  'full',
  'busy',
  'unavailable',
]);

/** One request of the format (`saves.save`), and what the format wants as its answer. */
export type Ask = <T>(service: string, given?: object) => Promise<T>;

/**
 * The account's side of a work's requests. Without a release it is about the version that is live. `allowed` says whether the one who
 * started the work is still signed in.
 */
export function askAccount(
  http: HttpClient,
  { workId, releaseId, test }: { workId: string; releaseId?: string; test?: boolean },
  allowed: () => boolean
): Ask {
  const url = `/api/works/${encodeURIComponent(workId)}/services`;
  const params = { ...(releaseId && { release: releaseId }), ...(test && { test: true }) };
  return async <T>(service: string, given: object = {}): Promise<T> => {
    if (!allowed()) throw new RequestError('unavailable', 'Nobody is signed in any more.');
    if (navigator.onLine === false)
      throw new RequestError('unavailable', 'There is no connection.');
    const body = { service, with: given };
    const keepalive = new TextEncoder().encode(JSON.stringify(body)).length <= OUTLIVES;
    try {
      const { result } = await firstValueFrom(
        http
          .post<{ result: T }>(url, body, { ...inlineErrors(), params, keepalive })
          .pipe(timeout(PATIENCE))
      );
      return result;
    } catch (error) {
      throw refusalOf(error);
    }
  };
}

/** `failed` is for a request that may have been done. With every other code, nothing has changed (MSG-29). */
export function refusalOf(error: unknown): RequestError {
  if (error instanceof HttpErrorResponse) {
    const { status } = error;
    const code = error.error?.code;
    if (CODES.has(code)) return new RequestError(code, error.error.detail ?? 'That didn’t work.');
    if (status === 429) return new RequestError('busy', 'Too much was asked. Wait a little.');
    if (status === 413) return new RequestError('too-large', 'That is too large.');
    if (status === 400) return new RequestError('invalid', 'The request has a mistake.');
    if (status === 401 || status === 403 || status === 404)
      return new RequestError('unavailable', 'The account doesn’t answer for this work.');
  }
  return new RequestError('failed', 'There was no answer. It may have worked or not.');
}

/** The format's services, kept by the account. */
export const accountServices = (ask: Ask) =>
  ({
    saves: {
      list: async () => (await ask<{ saves: SaveInfo[] }>('saves.list')).saves,
      load: (slot) => ask<Save | null>('saves.load', { slot }),
      save: (slot, data, revision) => ask('saves.save', { slot, data, revision }),
      delete: (slot, revision) => ask('saves.delete', { slot, revision }),
    },
    settings: {
      load: async () => (await ask<{ settings: Record<string, never> }>('settings.load')).settings,
      update: async (changes) =>
        (await ask<{ settings: Record<string, never> }>('settings.update', { changes })).settings,
    },
    scores: {
      submit: ({ id }, score) => ask('scores.submit', { board: id, score }),
      mine: ({ id }) => ask('scores.mine', { board: id }),
      top: async ({ id }) => (await ask<{ entries: never[] }>('scores.top', { board: id })).entries,
    },
    achievements: {
      unlock: (id) => ask('achievements.unlock', { id }),
      list: async () =>
        (
          await ask<{ achievements: { id: string; unlockedAt: string | null }[] }>(
            'achievements.list'
          )
        ).achievements,
    },
    // Only the server knows whether the person agreed to give this work their name.
    person: { get: () => ask<{ name: string | null }>('person.get') },
  }) satisfies Services;
