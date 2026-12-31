// The stand-in for Accounts (compose.e2e.yaml), which comes with @jagveerllc/platform: people, their workspaces and plans,
// set up through its test API as they would be in the account center. Its README lists the requests.
import type { Api, Role, Workspace } from './api.ts';
import { ACCOUNTS, RUN } from './env.ts';

export type AccountsWorkspace = { id: string; slug: string; name: string; kind: 'personal' | 'team' };
type Person = { sub: string; username: string; email: string };
export type AccountsReport = { reporter: string; category: string; reason: string | null; item: { kind: string; id: string; url: string } };

export async function accounts<T = unknown>(method: string, path: string, data?: object): Promise<T> {
  const res = await fetch(`${ACCOUNTS}/test${path}`, {
    method,
    headers: data === undefined ? {} : { 'Content-Type': 'application/json' },
    body: data === undefined ? undefined : JSON.stringify(data),
  });
  const text = await res.text();
  if (!res.ok) throw new Error(`Accounts: ${method} ${path}: ${res.status} ${text}`);
  return (text ? JSON.parse(text) : null) as T;
}

/** The person with this username, who gets a Personal workspace when they are new. */
export const person = (username: string) => accounts<Person>('POST', '/people', { username });

export const subjectOf = async (username: string) => (await person(username)).sub;

/** The verified address of a person the suite made. */
export const emailOf = (someone: { username: string | null }) => `${someone.username}@example.test`;

/** A fresh access token, without a browser. */
export async function userToken(username: string): Promise<string> {
  await person(username);
  return (await accounts<{ access_token: string }>('POST', `/people/${username}/tokens`)).access_token;
}

/** Ends every session of the person, as an idle timeout would. */
export const endSessions = (username: string) => accounts('DELETE', `/people/${username}/sessions`);

/** The person deletes their account. */
export const deleteAccount = (username: string) => accounts('DELETE', `/people/${username}`);

/** The person's Personal workspace, which may publish. */
export async function personalWorkspace(someone: Api): Promise<Workspace> {
  await person(someone.username!);
  return someone.personal();
}

/** A Team of this run's, which may publish, with a role for each username. */
export async function team(base: string, name: string, owner: string, roles: Record<string, Role> = {}): Promise<AccountsWorkspace> {
  for (const username of [owner, ...Object.keys(roles)]) await person(username);
  return accounts('POST', '/teams', { name: `${name} ${RUN}`, slug: `${base}-${RUN}`, owner, members: roles });
}

/** Gives the workspace a plan that may publish, or takes that away. Losing it also puts an event in Ayrport's feed. */
export const setPublishing = (workspaceId: string, allowed: boolean) =>
  accounts('PATCH', `/workspaces/${workspaceId}`, { features: allowed ? ['publish_games', 'ai'] : [] });

/** Everything Ayrport's server asks is refused with 503, until it is turned off again. */
export const setDown = (down: boolean) => accounts(down ? 'PUT' : 'DELETE', '/outage', down ? {} : undefined);

/** The last calls of Ayrport's server. */
export const requests = () => accounts<{ method: string; path: string; body: Record<string, unknown> | null }[]>('GET', '/requests');

export const reports = () => accounts<AccountsReport[]>('GET', '/reports');

/** A moderator hides the title or shows it again. Ayrport's server reads decisions every 30 seconds. */
export const decide = (workId: string, hidden: boolean) => accounts('POST', '/decisions', { kind: 'title', itemId: workId, hidden });

/** What Ayrport's server reserved for the workspace, and what it used of it. */
export const usageOf = async (workspaceId: string) =>
  (await accounts<{ workspaceId: string; state: 'active' | 'committed' | 'released'; used: number }[]>('GET', '/usage'))
    .filter((one) => one.workspaceId === workspaceId);
