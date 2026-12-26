// Where the stack under test is (README.md, "Environment"). The defaults are run.sh's.
import { fileURLToPath } from 'node:url';

const env = (name: string, fallback: string) => (process.env[name] || fallback).replace(/\/$/, '');

/** The app's port, which is also every game origin's port. */
export const HTTP_PORT = Number(process.env['HTTP_PORT'] || 18061);
/** The app (the frontend's nginx). The backend frames games only for exactly this origin (GameDelivery:AppOrigin). */
export const APP = env('APP', `http://app.ayrport.localhost:${HTTP_PORT}`);
/** Every launch gets its own host below this domain (GameDelivery:RootDomain). */
export const GAME_ROOT = process.env['GAME_ROOT_DOMAIN'] || 'games.ayrport.localhost';
/** The stand-in for Accounts, which also signs people in (compose.e2e.yaml). */
export const ACCOUNTS = env('ACCOUNTS', `http://localhost:${process.env['ACCOUNTS_PORT'] || 18063}`);
/** The compose project, for `docker exec` and `docker pause` on its containers. */
export const PROJECT = process.env['COMPOSE_PROJECT_NAME'] || 'ayrport-e2e';
/** A suffix that keeps this run's names (workspaces, games) apart from earlier runs on the same stack. */
export const RUN = process.env['E2E_RUN'] || Date.now().toString(36).slice(-5);
/** The repository root. */
export const ROOT = fileURLToPath(new URL('../../../', import.meta.url));
/** Files the suite keeps between specs (sessions, the rate-limit log). */
export const STATE_DIR = fileURLToPath(new URL('../test-results/.state/', import.meta.url));
