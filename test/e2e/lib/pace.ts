// The backend's rate limits are fixed (backend/Ayrport.Api/Startup/RateLimits.cs): per signed-in subject (for a
// /__session redemption, the launch's player; for a WebSocket handshake, the ticket's), or per client address for an
// anonymous caller, and every request from this suite reaches nginx from Docker's gateway address. So the suite paces the
// limited calls itself: a sliding one-minute log per policy for all users together (stricter than the backend for
// signed-in calls), kept in a file so it carries over between specs and Playwright runs. Staying under the limit in every
// 60 s span keeps it under the limit in every fixed window the backend counts.
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { STATE_DIR } from './env.ts';

/** The backend's permits per minute, less a margin for calls the browser makes on its own (a reload, say). */
const LIMITS = {
  /** POST /api/games/{id}/launch and POST /__session share this pacing limit (30 each). */
  launch: 26,
  /** POST .../uploads (5). */
  upload: 5,
  /** WebSocket handshakes (30). */
  socket: 26,
  /** POST .../media, per person (20); counted for everyone together here. */
  media: 18,
} as const;

export type Policy = keyof typeof LIMITS;

const WINDOW_MS = 61_000;
const FILE = `${STATE_DIR}pace.json`;

function read(): Record<string, number[]> {
  try {
    return existsSync(FILE) ? (JSON.parse(readFileSync(FILE, 'utf8')) as Record<string, number[]>) : {};
  } catch {
    return {};
  }
}

/** Waits until `count` more calls fit the policy's window, then records them as made now. */
export async function spend(policy: Policy, count = 1): Promise<void> {
  mkdirSync(STATE_DIR, { recursive: true });
  for (;;) {
    const log = read();
    const now = Date.now();
    const recent = (log[policy] ?? []).filter((at) => now - at < WINDOW_MS);
    if (recent.length + count <= LIMITS[policy]) {
      log[policy] = [...recent, ...Array<number>(count).fill(now)];
      writeFileSync(FILE, JSON.stringify(log));
      return;
    }
    const wait = WINDOW_MS - (now - recent[recent.length + count - LIMITS[policy] - 1]!) + 50;
    await new Promise((resolve) => setTimeout(resolve, Math.max(wait, 250)));
  }
}
