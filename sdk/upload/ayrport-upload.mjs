#!/usr/bin/env node
// SPDX-License-Identifier: Apache-2.0
// Ayrport upload script: sends a game package from a build pipeline with a personal API key, waits until Ayrport has
// checked it, gives the release its version label and notes, and optionally makes it the one players get. Node 20 or
// later, no dependencies.
//
//   AYRPORT_API_KEY=ayrport_pat_... node ayrport-upload.mjs --url https://app.example.org --game <game id> \
//     [--version 1.4.0] [--notes-file notes.txt] [--activate] [--timeout 600] game.zip
//
// The key comes only from the AYRPORT_API_KEY environment variable, never from an argument, so it stays out of
// process lists and shell history. Progress goes to stderr; the result is one JSON line on stdout:
// {"uploadId","releaseId","activated"}. The boolean records confirmation of an explicit activation request.
// Exit status: 0 done, 1 refused or failed, 2 usage.
import { realpathSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

export const USAGE = `Usage: AYRPORT_API_KEY=ayrport_pat_... ayrport-upload --url <app URL> --game <id>
                       [--version <label>] [--notes-file <path>] [--activate] [--timeout <seconds>] <package.zip>

  --url        The Ayrport app's address (or AYRPORT_URL). HTTPS, except for local development hosts.
  --game       The game's ID (or AYRPORT_GAME), the last part of its studio address.
  --version    The release's version label, one line of at most 40 characters (a tag or a build number).
  --notes-file A UTF-8 text file with the release's notes, at most 2000 characters: players see them on the
               game page when the release is active.
  --activate   Explicitly select the new release. New launches of a published game switch immediately.
               The key needs the Publish permission for this, besides Read and Write.
               Without this flag the new version stays inactive, even on a private draft.
               The JSON field "activated" records confirmation of the explicit request only.
  --timeout    Seconds to wait for the package to be checked (default 600).`;

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const KEY = /^ayrport_pat_[A-Za-z0-9_-]{43}$/;
const LOCAL_HOSTS = /^(localhost|127(?:\.\d{1,3}){3}|\[::1\]|.+\.localhost)$/i;
// The API's limits for a release's details (docs/workspaces.md, "Release versions and notes"); it checks the rest.
export const MAX_VERSION = 40;
export const MAX_NOTES = 2000;
// Control characters, line and paragraph separators and bidirectional overrides, which the API refuses.
const NOT_ONE_LINE = /[\u0000-\u001f\u007f-\u009f\u2028\u2029\u202a-\u202e\u2066-\u2069]/;
const NOT_NOTES = /[\u0000-\u0008\u000b-\u001f\u007f-\u009f\u2028\u2029\u202a-\u202e\u2066-\u2069]/;

export class UsageError extends Error {}

/** Reads the options from the arguments and the environment; throws {@link UsageError} for anything unusable. */
export function parseOptions(argv, env) {
  const options = {
    url: env.AYRPORT_URL,
    game: env.AYRPORT_GAME,
    key: env.AYRPORT_API_KEY,
    activate: false,
    version: undefined,
    notesFile: undefined,
    timeoutSeconds: 600,
    file: undefined,
    help: false,
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const value = () => {
      const next = argv[++i];
      if (next === undefined || next.startsWith('--')) throw new UsageError(`${arg} needs a value.`);
      return next;
    };
    switch (arg) {
      case '--url':
        options.url = value();
        break;
      case '--game':
        options.game = value();
        break;
      case '--timeout':
        options.timeoutSeconds = Number(value());
        break;
      case '--version':
        options.version = value();
        break;
      case '--notes-file':
        options.notesFile = value();
        break;
      case '--activate':
        options.activate = true;
        break;
      case '--help':
      case '-h':
        options.help = true;
        return options;
      default:
        if (arg.startsWith('-')) throw new UsageError(`Unknown option ${arg}.`);
        if (options.file !== undefined) throw new UsageError('Give one package.');
        options.file = arg;
    }
  }

  if (!options.file) throw new UsageError('Give the package (a ZIP file) to upload.');
  if (!options.key) throw new UsageError('Set AYRPORT_API_KEY to an API key.');
  if (!KEY.test(options.key)) throw new UsageError('AYRPORT_API_KEY is not an API key (ayrport_pat_...).');
  if (!options.game || !UUID.test(options.game))
    throw new UsageError('Give the game ID (--game or AYRPORT_GAME), a UUID.');
  if (!Number.isFinite(options.timeoutSeconds) || options.timeoutSeconds < 1 || options.timeoutSeconds > 86_400)
    throw new UsageError('--timeout is a number of seconds from 1 to 86400.');
  if (options.version !== undefined) {
    options.version = options.version.trim();
    if (!options.version || options.version.length > MAX_VERSION || NOT_ONE_LINE.test(options.version))
      throw new UsageError(`--version is one line of 1 to ${MAX_VERSION} characters.`);
  }
  options.origin = appOrigin(options.url);
  return options;
}

/** The app's origin. The key only ever goes over HTTPS, or to a local development host. */
export function appOrigin(url) {
  if (!url) throw new UsageError("Give the app's address (--url or AYRPORT_URL).");
  let parsed;
  try {
    parsed = new URL(url);
  } catch {
    throw new UsageError(`${url} is not an address.`);
  }
  if (parsed.username || parsed.password) throw new UsageError('The address must not contain credentials.');
  const local = LOCAL_HOSTS.test(parsed.hostname);
  if (parsed.protocol !== 'https:' && !(parsed.protocol === 'http:' && local))
    throw new UsageError('The address must use HTTPS (HTTP only for local development hosts).');
  return parsed.origin;
}

/**
 * The release notes in a file, as the API keeps them: UTF-8, line breaks as \n, trimmed. Undefined when the file is
 * blank; throws {@link UsageError} for a file the API would refuse.
 */
export async function readNotes(path, read = readFile) {
  let text;
  try {
    text = new TextDecoder('utf-8', { fatal: true }).decode(await read(path));
  } catch (error) {
    if (error instanceof TypeError) throw new UsageError(`${path} is not UTF-8 text.`);
    throw new UsageError(`Could not read ${path}: ${error.message}`);
  }
  const notes = text
    .replace(/^\uFEFF/, '')
    .replace(/\r\n?/g, '\n')
    .trim();
  if (!notes) return undefined;
  if (notes.length > MAX_NOTES) throw new UsageError(`The notes in ${path} are over ${MAX_NOTES} characters.`);
  if (NOT_NOTES.test(notes) || /\p{Cs}/u.test(notes))
    throw new UsageError(`The notes in ${path} have control characters or text direction overrides.`);
  return notes;
}

/** An answer Ayrport refused, with its problem `code` when it sent one. */
export class AyrportError extends Error {
  constructor(message, status, code) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * Uploads, waits, writes the notes and activates. `io` replaces the network, the clock, the files and the output in
 * tests. Returns `{uploadId, releaseId, activated}`; throws {@link AyrportError} when Ayrport refuses or the check
 * fails, and {@link UsageError} for an unusable notes file (before uploading anything).
 */
export async function upload(options, io = {}) {
  const fetchImpl = io.fetch ?? fetch;
  const wait = io.sleep ?? sleep;
  const now = io.now ?? Date.now;
  const log = io.log ?? ((line) => process.stderr.write(`${line}\n`));
  const read = io.readFile ?? readFile;
  const deadline = now() + options.timeoutSeconds * 1000;

  const call = async (method, url, body, contentType) => {
    const response = await fetchImpl(url, {
      method,
      headers: {
        Authorization: `Bearer ${options.key}`,
        Accept: 'application/json',
        ...(contentType === 'application/zip' ? { 'Ayrport-Release-Schema': '3' } : {}),
        ...(contentType ? { 'Content-Type': contentType } : {}),
      },
      body,
      // The API never redirects; following one could hand the key to another host.
      redirect: 'error',
    });
    const text = await response.text();
    let json = null;
    try {
      json = text ? JSON.parse(text) : null;
    } catch {
      // Not JSON (a proxy's error page): reported by status below.
    }
    return { status: response.status, json, retryAfter: response.headers.get('retry-after') };
  };

  const refused = (answer, doing) => {
    const code = typeof answer.json?.code === 'string' ? answer.json.code : undefined;
    const reason = typeof answer.json?.detail === 'string' ? answer.json.detail : `HTTP ${answer.status}.`;
    return new AyrportError(`${doing}: ${reason}${code ? ` (${code})` : ''}`, answer.status, code);
  };

  /** Waits as long as a 429 asks (Retry-After, else 15 s), or fails if that passes the deadline. */
  const backOff = async (answer, doing) => {
    const seconds = Number(answer.retryAfter);
    const ms = Number.isFinite(seconds) && seconds > 0 ? seconds * 1000 : 15_000;
    if (now() + ms > deadline) throw refused(answer, doing);
    log(`Ayrport asked to slow down; trying again in ${Math.ceil(ms / 1000)} s.`);
    await wait(ms);
  };

  /** Sends a request again while Ayrport asks to slow down. */
  const send = async (doing, method, url, body, contentType) => {
    for (;;) {
      const answer = await call(method, url, body, contentType);
      if (answer.status !== 429) return answer;
      await backOff(answer, doing);
    }
  };

  const notes = options.notesFile === undefined ? undefined : await readNotes(options.notesFile, read);
  if (options.notesFile !== undefined && notes === undefined) log(`${options.notesFile} is empty; no notes.`);
  const bytes = await read(options.file);

  // A key works in one workspace, and says which.
  const key = await send('API key refused', 'GET', `${options.origin}/api/api-keys/current`);
  if (key.status === 401)
    throw new AyrportError('Ayrport does not know this API key. It was revoked, has expired or is incomplete.', 401);
  if (key.status !== 200 || !key.json?.workspaceId) throw refused(key, 'API key refused');
  const game = `${options.origin}/api/workspaces/${encodeURIComponent(key.json.workspaceId)}/works/${options.game}`;

  log(`Uploading ${options.file} (${formatBytes(bytes.byteLength)})…`);
  const query = options.version ? `?version=${encodeURIComponent(options.version)}` : '';
  const created = await send('Upload refused', 'POST', `${game}/uploads${query}`, bytes, 'application/zip');
  if (created.status !== 202 || !created.json?.id) throw refused(created, 'Upload refused');
  const uploadId = created.json.id;
  log(`Uploaded as ${uploadId}; Ayrport is checking the package…`);

  let delay = 2000;
  let state = created.json;
  while (state.status !== 'Ready') {
    if (state.status === 'Failed') {
      const code = typeof state.errorCode === 'string' ? state.errorCode : undefined;
      const reason = typeof state.detail === 'string' ? state.detail : 'The studio shows why.';
      throw new AyrportError(
        `The package was not accepted. ${reason}${code ? ` (${code})` : ''}`,
        422,
        code
      );
    }
    if (now() + delay > deadline)
      throw new AyrportError(`The package was still being checked after ${options.timeoutSeconds} s.`, 0, 'timeout');
    await wait(delay);
    delay = Math.min(Math.round(delay * 1.5), 10_000);
    let answer;
    try {
      answer = await call('GET', `${game}/uploads/${uploadId}`);
    } catch (error) {
      log(`Could not reach Ayrport (${error.message}); trying again.`);
      continue;
    }
    if (answer.status === 429) {
      await backOff(answer, 'Status refused');
      continue;
    }
    if (answer.status >= 500) {
      log(`Ayrport answered ${answer.status}; trying again.`);
      continue;
    }
    if (answer.status !== 200 || !answer.json) throw refused(answer, 'Status refused');
    state = answer.json;
  }
  const releaseId = state.releaseId;
  log(`Ready: release ${releaseId}${options.version ? ` (${options.version})` : ''}.`);
  const unconfirmed = { uploadId, releaseId, activated: false };

  /**
   * Changes the game as it is now: Ayrport refuses the change if someone else's comes in between. The release exists
   * from here on: a failure still reports it, so the pipeline can name it.
   */
  const change = async (doing, method, path, body) => {
    try {
      const current = await send(doing, 'GET', game);
      if (current.status !== 200) throw refused(current, doing);
      const answer = await send(
        doing,
        method,
        game + path,
        JSON.stringify({ ...body, stateToken: current.json?.stateToken }),
        'application/json'
      );
      if (answer.status !== 200) throw refused(answer, doing);
    } catch (error) {
      error.result ??= unconfirmed;
      throw error;
    }
  };

  if (notes !== undefined) {
    await change('Release notes refused', 'PATCH', `/releases/${encodeURIComponent(releaseId)}`, { notes });
    log('Release notes saved.');
  }

  if (!options.activate) {
    log('No activation requested. The version stays inactive until you activate it in Studio or through the API.');
    return unconfirmed;
  }
  await change('Activation refused', 'PUT', '/active-release', { releaseId });
  log('Activation confirmed. Publication is a separate step.');
  return { uploadId, releaseId, activated: true };
}

function formatBytes(bytes) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KiB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MiB`;
}

/** The command line: returns the exit status. */
export async function main(argv, env, io = {}) {
  const out = io.stdout ?? ((line) => process.stdout.write(`${line}\n`));
  const err = io.log ?? ((line) => process.stderr.write(`${line}\n`));
  let options;
  try {
    options = parseOptions(argv, env);
  } catch (error) {
    if (!(error instanceof UsageError)) throw error;
    err(error.message);
    err(USAGE);
    return 2;
  }
  if (options.help) {
    out(USAGE);
    return 0;
  }
  try {
    out(JSON.stringify(await upload(options, { ...io, log: err })));
    return 0;
  } catch (error) {
    if (error instanceof UsageError) {
      err(error.message);
      return 2;
    }
    err(error instanceof AyrportError ? error.message : `Upload failed: ${error.message}`);
    if (error.result) {
      err('Explicit activation was not confirmed. Check the studio for the active release.');
      out(JSON.stringify(error.result));
    }
    return 1;
  }
}

// Its own path without links, as import.meta.url is: a link to the script must send the ZIP too.
if (process.argv[1] && import.meta.url === pathToFileURL(realpathSync(process.argv[1])).href) {
  process.exitCode = await main(process.argv.slice(2), process.env);
}
