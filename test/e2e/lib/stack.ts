// The compose stack's containers, for what neither a browser nor the API can do: read and seed the database, freeze a
// service, read the server's log.
import { execFileSync } from 'node:child_process';
import { PROJECT } from './env.ts';

const container = (service: string) => `${PROJECT}-${service}-1`;
const docker = (...args: string[]) =>
  execFileSync('docker', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], maxBuffer: 256 * 1024 * 1024 });

/** One SQL statement's rows (psql -tA) in the stack's database (compose.yaml's ayrport/ayrport defaults). */
export function psql(sql: string): string {
  return docker('exec', container('postgres'), 'psql', '-U', 'ayrport', '-d', 'ayrport', '-v', 'ON_ERROR_STOP=1', '-tAc', sql).trim();
}

/** A SQL string literal. */
export const literal = (value: string) => `'${value.replace(/'/g, "''")}'`;

/** Freezes a service, which then answers nobody but forgets nothing. */
export const pauseService = (service: string) => docker('pause', container(service));
export const resumeService = (service: string) => docker('unpause', container(service));

/**
 * What the server logged as an error since it started: each with its next lines, which say what failed. Statements that
 * the code expects to fail are left out (a first start asks for a table that isn't there yet): whoever runs a statement
 * logs what it means.
 */
export const serverErrors = (): string[] =>
  (docker('logs', container('backend')).match(/^(?:fail|crit): (?!Microsoft\.EntityFrameworkCore\.Database\.Command).*(?:\n .*){0,3}/gm) ?? [])
    // accounts.spec.ts takes Accounts away on purpose, and the workers that ask it say so.
    .filter((error) => !error.includes('AccountsUnavailableException'));
