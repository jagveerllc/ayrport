import { HttpErrorResponse } from '@angular/common/http';

const INTERVAL_MS = 2000;

/** The answers that asking again won't change: signed out, no access, or removed. */
const FINAL_STATUSES = new Set([401, 403, 404]);

/**
 * Reads something every two seconds until `done` accepts it. A read that fails (a dropped connection, a restart) is
 * tried again; one that is refused throws its error. Null once `deadlineMs` has passed or `active` says to stop.
 */
export async function poll<T>(
  read: () => Promise<T>,
  done: (value: T) => boolean,
  options: { deadlineMs: number; active: () => boolean }
): Promise<T | null> {
  const deadline = Date.now() + options.deadlineMs;
  while (Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, INTERVAL_MS));
    if (!options.active()) return null;
    try {
      const value = await read();
      if (!options.active()) return null;
      if (done(value)) return value;
    } catch (error) {
      if (error instanceof HttpErrorResponse && FINAL_STATUSES.has(error.status)) throw error;
    }
  }
  return null;
}
