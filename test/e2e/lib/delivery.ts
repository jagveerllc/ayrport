// Work delivery without a browser (docs/contracts.md, "Work host and bridge"): the launch's one-use ticket, its
// redemption on the launch's own origin for the work cookie, and file requests with that cookie.
import type { Api, Launch } from './api.ts';
import { WORK_ROOT, HTTP_PORT } from './env.ts';
import { raw, setCookies, type RawResponse } from './http.ts';
import { spend } from './pace.ts';

/** The cookie the work origin sets (`__Host-ayrport-work` over HTTPS; compose's work origins are plain HTTP). */
export const WORK_COOKIE = 'ayrport-work';

export type Ticket = { origin: string; host: string; launchId: string; ticket: string };

/** The parts of a launch: its origin, host, launch id (the g-l label) and the fragment's ticket. */
export function ticketOf(launch: Launch): Ticket {
  const url = new URL(launch.embedUrl);
  const ticket = new URLSearchParams(url.hash.slice(1)).get('ticket');
  if (!ticket) throw new Error(`no ticket in ${launch.embedUrl}`);
  return { origin: url.origin, host: url.host, launchId: url.hostname.split('.')[0]!.slice(3), ticket };
}

/** A work host for a launch id (32 hex digits) that the backend never issued. */
export const workHost = (launchId: string) => `g-l${launchId}.${WORK_ROOT}:${HTTP_PORT}`;

/** Launches the work as `api` and returns its ticket; throws unless the launch is allowed. */
export async function launchTicket(api: Api, workId: string, preview = false): Promise<Ticket> {
  const launch = await api.launch(workId, preview);
  if (launch.status !== 200) throw new Error(`${api.name}: launch ${workId} → ${launch.status} ${launch.text}`);
  return ticketOf(launch.json);
}

/** POST /__session with the ticket on `host` (the launch's own by default); the work cookie when it's accepted. */
export async function redeem(ticket: Ticket, host = ticket.host): Promise<{ status: number; cookie: string | null; response: RawResponse }> {
  await spend('launch');
  const response = await raw({
    method: 'POST',
    url: `http://${host}/__session`,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ ticket: ticket.ticket }),
  });
  const cookie = setCookies(response).find((c) => c.startsWith(`${WORK_COOKIE}=`)) ?? null;
  return { status: response.status, cookie, response };
}

/** A launched and redeemed session: the origin and its cookie. */
export async function openSession(api: Api, workId: string, preview = false): Promise<Ticket & { cookie: string }> {
  const ticket = await launchTicket(api, workId, preview);
  const redeemed = await redeem(ticket);
  if (redeemed.status !== 204 || !redeemed.cookie) throw new Error(`redeem → ${redeemed.status} ${redeemed.response.text}`);
  return { ...ticket, cookie: redeemed.cookie };
}

/** A request on a work host, with the session cookie when given. */
export function workFile(
  host: string,
  path: string,
  options: { cookie?: string | null; method?: 'GET' | 'HEAD'; range?: string; headers?: Record<string, string> } = {}
): Promise<RawResponse> {
  const headers: Record<string, string> = { ...options.headers };
  if (options.cookie) headers['Cookie'] = options.cookie;
  if (options.range) headers['Range'] = options.range;
  return raw({ method: options.method ?? 'GET', url: `http://${host}${path}`, headers });
}
