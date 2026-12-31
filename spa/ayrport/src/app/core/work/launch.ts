import { HttpClient } from '@angular/common/http';
import {
  EMPTY,
  Observable,
  defer,
  filter,
  forkJoin,
  fromEvent,
  map,
  merge,
  switchMap,
  take,
  tap,
  throwError,
  timeout,
  timer,
} from 'rxjs';
import { ALLOW, entryAddress } from '@jagveerllc/ayrport-player/serving';
import { inlineErrors } from '@jagveerllc/platform/http';

/**
 * What the frame of every work may do, as `SANDBOX` and `ALLOW` of the format's player say it. Angular wants these two written
 * into a template, so a test compares them.
 */
export { SANDBOX } from '@jagveerllc/ayrport-player/serving';
/**
 * A right that names nobody is for the address in `src`. These frames have none, because a new `src` would be a step in the
 * person's history, so each right names everybody. Firefox forgets the name of a single address without `src`.
 */
export const RIGHTS = ALLOW.split('; ')
  .map((right) => (right.includes(' ') ? right : `${right} *`))
  .join('; ');

/** What to open: nothing for the whole work, a chapter or a preview by its id in the file, and a maker's own test. */
export interface LaunchRequest {
  chapter?: string;
  preview?: string;
  test?: true;
  /** Only in a test. Without it, the version that is live. */
  release?: string;
  /** Loaded before the person gets there. It counts once `shown` says so. */
  ahead?: true;
}

export interface LaunchPreview {
  id: string;
  mode: string;
  title: string;
  objective?: string;
  seconds: number;
  /** The chapter that goes on where the preview ends. */
  continueAt?: string;
}

/** The part of the file's contents list that the player needs. */
export interface LaunchContents {
  id: string;
  version: string;
  fingerprint: string;
  title: string;
  language: string;
  action?: string;
  display?: { layout?: string; sound?: string };
  requires?: readonly string[];
  uses?: readonly string[];
  boards?: readonly { id: string; order: string }[];
  achievements?: readonly { id: string; title?: string }[];
}

/** One start of a work, on an origin of its own (`POST /api/works/{id}/launch`). */
export interface Launch {
  launchId: string;
  releaseId: string;
  /** The page that lets the frame in. It works once. */
  address: string;
  origin: string;
  expiresAt: string;
  /** Where the work begins, as its file has it. */
  entry: string;
  chapter: string | null;
  bytes: number;
  /** Somebody is signed in, whose account keeps the progress. */
  canSave: boolean;
  preview: LaunchPreview | null;
  contents: LaunchContents;
}

const workUrl = (workId: string) => `/api/works/${encodeURIComponent(workId)}`;

export const requestLaunch = (
  http: HttpClient,
  workId: string,
  request: LaunchRequest = {}
): Observable<Launch> =>
  http.post<Launch>(`${workUrl(workId)}/launch`, request, {
    ...inlineErrors(),
    priority: request.ahead ? 'low' : 'auto',
  });

/** Says that the person got to a preview that was loaded ahead, or won it. */
export const reportLaunch = <T>(
  http: HttpClient,
  workId: string,
  { launchId }: Launch,
  what: 'shown' | 'won'
): Observable<T> =>
  http.post<T>(
    `${workUrl(workId)}/launches/${encodeURIComponent(launchId)}/${what}`,
    null,
    inlineErrors()
  );

/** What a frame needs of a launch. */
type Door = Pick<Launch, 'address' | 'origin' | 'entry'>;

/** The launch, when it is on an origin of its own. A work is a stranger's code: it never runs on the app's. */
export function checkLaunch<T extends Door>(launch: T, appOrigin: string): T {
  const { origin, protocol, hostname } = new URL(launch.origin);
  const local =
    ['localhost', '127.0.0.1', '[::1]'].includes(hostname) || hostname.endsWith('.localhost');
  if (
    origin !== launch.origin ||
    origin === appOrigin ||
    (protocol !== 'https:' && !(protocol === 'http:' && local))
  )
    throw new Error('The work has a wrong origin.');
  if (
    new URL(launch.address).origin !== origin ||
    new URL(entryAddress(origin, launch.entry)).origin !== origin
  )
    throw new Error('The work has a wrong address.');
  return launch;
}

/** Why the frame wasn't let in, with a code of the API's problems. */
export class LaunchRefused extends Error {
  constructor(readonly code: string) {
    super(`The launch was refused: ${code}`);
  }
}

/** How long the page that lets the frame in may take, and how long it may stay silent once it is there. */
const PATIENCE = 30_000;
const SILENCE = 5_000;

/**
 * Leads the frame to the page that lets it in, and answers once it is. Nothing of the work runs before that. Then make the
 * `Host` and call `enter`. No step adds an entry to the browser's history.
 */
export function admit(frame: HTMLIFrameElement, launch: Door): Observable<void> {
  return defer(() => {
    const child = frame.contentWindow!;
    const answer = fromEvent<MessageEvent>(frame.ownerDocument.defaultView!, 'message').pipe(
      filter(({ source, origin }) => source === child && origin === launch.origin),
      map(({ data }) => (data && typeof data === 'object' ? data : {})),
      filter(({ ayrport }) => ayrport === 'open' || ayrport === 'refused'),
      tap(({ ayrport, code }) => {
        if (ayrport === 'refused')
          throw new LaunchRefused(typeof code === 'string' ? code : 'unavailable');
      }),
      take(1)
    );
    // The host takes the next page that loads for the work's own, so this one has to be over. The frame's first, empty
    // page can still load meanwhile. It is the only one that this page can look into.
    const loaded = fromEvent(frame, 'load').pipe(
      filter(() => !frame.contentDocument),
      take(1)
    );
    const silent = loaded.pipe(
      switchMap(() => timer(SILENCE)),
      map(() => {
        throw new LaunchRefused('unavailable');
      })
    );
    const admitted = forkJoin([answer, loaded]).pipe(
      timeout({ first: PATIENCE, with: () => throwError(() => new LaunchRefused('unavailable')) })
    );
    return merge(
      admitted,
      silent,
      defer(() => {
        child.location.replace(launch.address);
        return EMPTY;
      })
    ).pipe(
      take(1),
      map(() => undefined)
    );
  });
}

export function enter(frame: HTMLIFrameElement, { origin, entry }: Door): void {
  frame.contentWindow!.location.replace(entryAddress(origin, entry));
}
