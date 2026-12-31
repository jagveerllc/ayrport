import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, symlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { appOrigin, main, parseOptions, readNotes, upload, UsageError } from './ayrport-upload.mjs';

const KEY = `ayrport_pat_${'A'.repeat(43)}`;
const GAME = '5f0c7c1e-8f8e-4b8e-9d7c-0a1b2c3d4e5f';
const UPLOAD = '1b2c3d4e-5f60-4a1b-8c2d-3e4f5a6b7c8d';
const RELEASE = '9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c6d';
const APP = 'https://app.example.test';
const BASE = `${APP}/api/workspaces/ws-1/games/${GAME}`;

function json(status, body, headers = {}) {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

const ZIP = new Uint8Array([0x50, 0x4b, 3, 4]);
const text = (value) => new TextEncoder().encode(value);

const workspace = () => json(200, { workspaceId: 'ws-1' });
const current = (stateToken) => json(200, { id: GAME, stateToken });

/** A fake Ayrport: answers each request from `answers` in order and records them; `files` are the readable files. */
function fakeAyrport(answers, files = {}) {
  const requests = [];
  let clock = 0;
  return {
    requests,
    io: {
      fetch: async (url, init) => {
        requests.push({ url, ...init });
        const next = answers.shift();
        assert.ok(next, `unexpected request ${init.method} ${url}`);
        if (next instanceof Error) throw next;
        return next;
      },
      sleep: async (ms) => {
        clock += ms;
      },
      now: () => clock,
      readFile: async (path) => {
        const file = files[path] ?? ZIP;
        if (file instanceof Error) throw file;
        return file;
      },
      log: () => {},
    },
  };
}

const options = (overrides = {}) =>
  parseOptions(['--url', 'https://app.example.test/', '--game', GAME, 'game.zip'], {
    AYRPORT_API_KEY: KEY,
    ...overrides,
  });

test('reads options from arguments and the environment, and keeps the key out of arguments', () => {
  const fromEnv = parseOptions(['--activate', 'game.zip'], {
    AYRPORT_URL: 'https://app.example.test/studio',
    AYRPORT_GAME: GAME,
    AYRPORT_API_KEY: KEY,
  });
  assert.equal(fromEnv.origin, 'https://app.example.test');
  assert.equal(fromEnv.activate, true);
  assert.equal(fromEnv.timeoutSeconds, 600);

  const env = { AYRPORT_URL: 'https://app.example.test', AYRPORT_GAME: GAME };
  assert.throws(() => parseOptions(['--key', KEY, 'game.zip'], env), /Unknown option/);
  assert.throws(() => parseOptions(['game.zip'], env), /Set AYRPORT_API_KEY/);
  assert.throws(() => parseOptions(['game.zip'], { ...env, AYRPORT_API_KEY: 'eyJhbGciOi' }), /not an API key/);
  assert.throws(() => parseOptions([], { ...env, AYRPORT_API_KEY: KEY }), /ZIP/);
  assert.throws(() => parseOptions(['a.zip', 'b.zip'], { ...env, AYRPORT_API_KEY: KEY }), /one package/);
  assert.throws(() => parseOptions(['--game', 'not-a-uuid', 'game.zip'], { ...env, AYRPORT_API_KEY: KEY }), /UUID/);
  assert.throws(() => parseOptions(['--timeout', '0', 'game.zip'], { ...env, AYRPORT_API_KEY: KEY }), /--timeout/);
  assert.throws(() => parseOptions(['--url'], env), /needs a value/);
  assert.equal(parseOptions(['--help'], {}).help, true);
});

test('sends the key only over HTTPS, or to a local development host', () => {
  assert.equal(appOrigin('https://app.example.test/x?y'), 'https://app.example.test');
  assert.equal(appOrigin('http://app.ayrport.localhost:8080'), 'http://app.ayrport.localhost:8080');
  assert.equal(appOrigin('http://127.0.0.1:5084'), 'http://127.0.0.1:5084');
  assert.throws(() => appOrigin('http://app.example.test'), UsageError);
  assert.throws(() => appOrigin('https://user:pass@app.example.test'), /credentials/);
  assert.throws(() => appOrigin('ftp://app.example.test'), /HTTPS/);
  assert.throws(() => appOrigin('nonsense'), /not an address/);
});

test('uploads the ZIP, waits for the check and activates the release', async () => {
  const { io, requests } = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, gameId: GAME, status: 'Pending', archiveBytes: 4, releaseId: null, errorCode: null }),
    json(200, { id: UPLOAD, gameId: GAME, status: 'Processing', archiveBytes: 4, releaseId: null, errorCode: null }),
    json(429, { code: 'rate-limited', detail: 'Too many requests.' }, { 'Retry-After': '3' }),
    new TypeError('fetch failed'),
    json(502, undefined),
    json(200, { id: UPLOAD, gameId: GAME, status: 'Ready', archiveBytes: 4, releaseId: RELEASE, errorCode: null }),
    current('state-1'),
    json(200, { id: GAME, activeReleaseId: RELEASE }),
  ]);

  const result = await upload({ ...options(), activate: true }, io);

  assert.deepEqual(result, { uploadId: UPLOAD, releaseId: RELEASE, activated: true });
  assert.deepEqual(
    requests.map((r) => `${r.method} ${r.url}`),
    [
      `GET ${APP}/api/api-keys/current`,
      `POST ${BASE}/uploads`,
      ...Array(5).fill(`GET ${BASE}/uploads/${UPLOAD}`),
      `GET ${BASE}`,
      `PUT ${BASE}/active-release`,
    ]
  );
  for (const request of requests) {
    assert.equal(request.headers.Authorization, `Bearer ${KEY}`);
    assert.equal(request.redirect, 'error');
  }
  assert.equal(requests[1].headers['Content-Type'], 'application/zip');
  assert.deepEqual(JSON.parse(requests.at(-1).body), { releaseId: RELEASE, stateToken: 'state-1' });
});

test('without --activate the command leaves the release inactive', async () => {
  const { io, requests } = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Ready', releaseId: RELEASE }),
  ]);
  const out = [];
  const logs = [];
  const status = await main(
    ['--url', 'https://app.example.test', '--game', GAME, 'game.zip'],
    { AYRPORT_API_KEY: KEY },
    { ...io, log: (line) => logs.push(line), stdout: (line) => out.push(line) }
  );
  assert.equal(status, 0);
  assert.deepEqual(requests.map((r) => r.method), ['GET', 'POST']);
  assert.deepEqual(out.map((line) => JSON.parse(line)), [{ uploadId: UPLOAD, releaseId: RELEASE, activated: false }]);
  assert.match(logs.join('\n'), /No activation requested.*inactive/);
});

test('reports a refused key, a refused upload, a failed check and a timeout', async () => {
  const revoked = fakeAyrport([json(401, undefined)]);
  await assert.rejects(upload(options(), revoked.io), { message: /does not know this API key/, status: 401 });
  assert.equal(revoked.requests.length, 1);

  const refused = fakeAyrport([
    workspace(),
    json(402, { code: 'publishing-plan-required', detail: 'Publishing plan required.', status: 402 }),
  ]);
  await assert.rejects(upload(options(), refused.io), {
    message: 'Upload refused: Publishing plan required. (publishing-plan-required)',
    code: 'publishing-plan-required',
  });

  const failed = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Pending' }),
    json(200, { id: UPLOAD, status: 'Failed', releaseId: null, errorCode: 'missing-index' }),
  ]);
  await assert.rejects(upload(options(), failed.io), { code: 'missing-index' });

  const explained = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Pending' }),
    json(200, {
      id: UPLOAD,
      status: 'Failed',
      releaseId: null,
      errorCode: 'package-index-in-subfolder',
      detail: 'index.html is in a folder with other files beside it.',
    }),
  ]);
  await assert.rejects(upload(options(), explained.io), {
    message:
      'The package was not accepted. index.html is in a folder with other files beside it. ' +
      '(package-index-in-subfolder)',
  });

  const slow = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Pending' }),
    ...Array.from({ length: 20 }, () => json(200, { id: UPLOAD, status: 'Processing' })),
  ]);
  await assert.rejects(upload({ ...options(), timeoutSeconds: 30 }, slow.io), { code: 'timeout' });
  assert.ok(slow.requests.length < 22);
});

test('the command prints one JSON line, and the release when activation is refused', async () => {
  const out = [];
  const logs = [];
  const { io } = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Ready', releaseId: RELEASE }),
    current('state-1'),
    json(409, { code: 'title-hidden', detail: 'A moderator has hidden this title.' }),
  ]);
  const status = await main(
    ['--url', 'https://app.example.test', '--game', GAME, '--activate', 'game.zip'],
    { AYRPORT_API_KEY: KEY },
    { ...io, log: (line) => logs.push(line), stdout: (line) => out.push(line) }
  );
  assert.equal(status, 1);
  assert.match(logs.join('\n'), /Explicit activation was not confirmed/);
  assert.deepEqual(
    out.map((line) => JSON.parse(line)),
    [{ uploadId: UPLOAD, releaseId: RELEASE, activated: false }]
  );

  const usage = [];
  assert.equal(await main([], {}, { log: (line) => usage.push(line), stdout: () => {} }), 2);
  assert.match(usage.join('\n'), /Usage:/);
});

test('reads a version label and a notes file', () => {
  const withDetails = options();
  assert.equal(withDetails.version, undefined);
  const env = { AYRPORT_API_KEY: KEY };
  const args = ['--url', 'https://app.example.test', '--game', GAME];
  const parsed = parseOptions([...args, '--version', ' 1.4.0+build 7 ', '--notes-file', 'notes.md', 'game.zip'], env);
  assert.equal(parsed.version, '1.4.0+build 7');
  assert.equal(parsed.notesFile, 'notes.md');
  assert.throws(() => parseOptions([...args, '--version', 'x'.repeat(41), 'game.zip'], env), /--version/);
  assert.throws(() => parseOptions([...args, '--version', '1.0\nrc', 'game.zip'], env), /--version/);
  assert.throws(() => parseOptions([...args, '--version', '1.0\u202e', 'game.zip'], env), /--version/);
  assert.throws(() => parseOptions([...args, '--version', '  ', 'game.zip'], env), /--version/);
  assert.throws(() => parseOptions([...args, 'game.zip', '--notes-file'], env), /needs a value/);
});

test('keeps notes the way the API does, and refuses what it would refuse', async () => {
  const files = {
    'notes.md': text('\uFEFF  Faster loading.\r\n\r\n- Fixed\tsaves \u{1F680}\r\n  '),
    'blank.md': text(' \r\n\t'),
    'long.md': text('x'.repeat(2001)),
    'bidi.md': text('Fixed \u202eevil'),
    'control.md': text('Fixed\u0007'),
    'latin1.md': new Uint8Array([0x46, 0xe9, 0x74, 0x65]),
  };
  const read = async (path) => {
    if (!(path in files)) throw Object.assign(new Error(`ENOENT: no such file, open '${path}'`), { code: 'ENOENT' });
    return files[path];
  };
  assert.equal(await readNotes('notes.md', read), 'Faster loading.\n\n- Fixed\tsaves \u{1F680}');
  assert.equal(await readNotes('blank.md', read), undefined);
  assert.equal((await readNotes('long.md', read).catch((e) => e)).constructor, UsageError);
  await assert.rejects(readNotes('long.md', read), /over 2000 characters/);
  await assert.rejects(readNotes('bidi.md', read), /direction overrides/);
  await assert.rejects(readNotes('control.md', read), /control characters/);
  await assert.rejects(readNotes('latin1.md', read), /not UTF-8/);
  await assert.rejects(readNotes('missing.md', read), /Could not read missing\.md/);
});

test('uploads with the version, saves the notes, then activates', async () => {
  const { io, requests } = fakeAyrport(
    [
      workspace(),
      json(202, { id: UPLOAD, status: 'Pending', releaseId: null }),
      json(200, { id: UPLOAD, status: 'Ready', releaseId: RELEASE }),
      current('state-1'),
      json(429, { code: 'rate-limited', detail: 'Too many requests.' }, { 'Retry-After': '1' }),
      json(200, { id: RELEASE, version: '1.4.0+build 7', notes: 'Faster loading.' }),
      current('state-2'),
      json(200, { id: GAME, activeReleaseId: RELEASE }),
    ],
    { 'notes.md': text('Faster loading.\r\n') }
  );

  const result = await upload({ ...options(), version: '1.4.0+build 7', notesFile: 'notes.md', activate: true }, io);

  assert.deepEqual(result, { uploadId: UPLOAD, releaseId: RELEASE, activated: true });
  assert.deepEqual(
    requests.map((r) => `${r.method} ${r.url}`),
    [
      `GET ${APP}/api/api-keys/current`,
      `POST ${BASE}/uploads?version=1.4.0%2Bbuild%207`,
      `GET ${BASE}/uploads/${UPLOAD}`,
      `GET ${BASE}`,
      `PATCH ${BASE}/releases/${RELEASE}`,
      `PATCH ${BASE}/releases/${RELEASE}`,
      `GET ${BASE}`,
      `PUT ${BASE}/active-release`,
    ]
  );
  assert.deepEqual(JSON.parse(requests[4].body), { notes: 'Faster loading.', stateToken: 'state-1' });
  assert.deepEqual(JSON.parse(requests.at(-1).body), { releaseId: RELEASE, stateToken: 'state-2' });
  assert.equal(requests[4].headers['Content-Type'], 'application/json');
  assert.equal(requests[4].headers.Authorization, `Bearer ${KEY}`);
});

test('a refused notes file stops before the upload, and refused notes still report the release', async () => {
  const usage = [];
  const nothing = fakeAyrport([], { 'notes.md': text('x'.repeat(2001)) });
  const args = ['--url', 'https://app.example.test', '--game', GAME];
  const status = await main(
    [...args, '--notes-file', 'notes.md', 'game.zip'],
    { AYRPORT_API_KEY: KEY },
    {
      ...nothing.io,
      log: (line) => usage.push(line),
      stdout: () => {},
    }
  );
  assert.equal(status, 2);
  assert.equal(nothing.requests.length, 0);
  assert.match(usage.join('\n'), /over 2000 characters/);

  const out = [];
  const stopped = fakeAyrport(
    [
      workspace(),
      json(202, { id: UPLOAD, status: 'Ready', releaseId: RELEASE }),
      current('state-1'),
      json(409, { code: 'game-conflict', detail: 'The game changed.' }),
    ],
    { 'notes.md': text('Fixed saves.') }
  );
  const failed = await main(
    [...args, '--notes-file', 'notes.md', '--activate', 'game.zip'],
    { AYRPORT_API_KEY: KEY },
    { ...stopped.io, stdout: (line) => out.push(line) }
  );
  assert.equal(failed, 1);
  assert.equal(stopped.requests.length, 4);
  assert.deepEqual(
    out.map((line) => JSON.parse(line)),
    [{ uploadId: UPLOAD, releaseId: RELEASE, activated: false }]
  );

  const dropped = fakeAyrport([
    workspace(),
    json(202, { id: UPLOAD, status: 'Ready', releaseId: RELEASE }),
    new TypeError('fetch failed'),
  ]);
  await assert.rejects(upload({ ...options(), activate: true }, dropped.io), {
    message: 'fetch failed',
    result: { uploadId: UPLOAD, releaseId: RELEASE, activated: false },
  });
});

test('the script also runs through a link to it', () => {
  const folder = mkdtempSync(join(tmpdir(), 'ayrport-upload-'));
  try {
    const link = join(folder, 'upload.mjs');
    symlinkSync(fileURLToPath(new URL('./ayrport-upload.mjs', import.meta.url)), link);
    const { status, stdout, stderr } = spawnSync(process.execPath, [link], { encoding: 'utf8', env: {} });
    assert.notEqual(status, 0);
    assert.notEqual(stdout + stderr, '');
  } finally {
    rmSync(folder, { recursive: true });
  }
});
