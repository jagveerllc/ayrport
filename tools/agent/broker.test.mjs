import { test } from 'node:test';
import assert from 'node:assert/strict';
import { once } from 'node:events';
import { setTimeout as delay } from 'node:timers/promises';
import { configuration } from './broker.mjs';
import { prepare, proposal } from './contract.mjs';
import { answer, request, completion, serve, config } from './fixture.mjs';

const run = (_prompt, _signal, infer) => infer();

test('closed by default and rejects insecure configuration', () => {
  assert.throws(() => configuration({}));
  for (const url of ['http://local', 'https://u:p@host/path', 'https://host/path?q=x']) {
    assert.throws(() => configuration({ AYRPORT_BROKER_ENABLED: 'true', AYRPORT_PROVIDER_URL: url,
      AYRPORT_PROVIDER: 'Test', AYRPORT_MAXIMUM_MICROS: '1500', AYRPORT_BROKER_TOKEN: config.token, AYRPORT_PROVIDER_TOKEN: config.upstream, AYRPORT_MODEL: 'test' }));
  }
});

test('invalid grants cannot authorize access', () => {
  const file = request().files[0];
  for (const invalid of [
    { expiresAt: new Date(0).toISOString() }, { expiresAt: new Date(Date.now() + 60_000).toISOString() },
    { files: [] }, { files: [file, file] }, { maximumTokens: 99999 }, { tools: ['shell'] },
    { provider: 'Other' }, { model: 'other' }, { maximumMicros: 15001 }, { maximumMicros: 1 },
    { requestId: 'x' }, { brief: 'password=very-secret' },
    ...['../escape', 'dist/pkg.js', '/root', '.opencode/plugin/x.js', 'AGENTS.md', 'node_modules/app']
      .map(path => ({ files: [{ ...file, path }] })),
    ...['{"password":"test"}', '{"apiKey":"test"}', 'client_secret=secret', 'auth_token: test']
      .map(text => ({ files: [{ path: 'config.json', text }] })),
    { files: [{ ...file, end: 11 }] }, { files: [{ ...file, start: null }] },
    { files: [{ ...file, text: '\ud800x' }] },
    { files: [{ path: file.path, text: '語'.repeat(10000) }] },
    { files: [{ path: file.path, text: '"'.repeat(15000) }] }
  ]) assert.throws(() => prepare({ ...request(), ...invalid }, config));
});

test('scoped JSON only, no tool output or expanding edits', () => {
  const grant = prepare(request(), config);
  for (const data of [
    { ...answer, publish: true }, { ...answer, edits: [] },
    { ...answer, edits: [...answer.edits, ...answer.edits] },
    { ...answer, edits: [{ path: 'other', text: 'x' }] },
    { ...answer, edits: [{ ...answer.edits[0], start: 0 }] }
  ]) assert.throws(() => proposal(grant, { content: JSON.stringify(data) }));
});

test('authenticated single-use dispatch uses fixed model, URL and credential', async t => {
  const calls = [];
  const send = await serve(t, { run, dispatch: async (url, options) => {
    calls.push({ url, ...options });
    return Response.json(completion());
  } });
  const grant = request();
  assert.equal((await send(grant, 'bad')).status, 401);
  const result = await send(grant);
  assert.equal(result.status, 200);
  assert.deepEqual(await result.json(), {
    ...answer, requestId: grant.requestId, revision: grant.revision, inputTokens: 123, outputTokens: 25
  });
  assert.equal((await send(grant)).status, 409);
  assert.equal(calls.length, 1);
  const [call] = calls;
  assert.equal(call.url, config.url);
  assert.equal(call.redirect, 'error');
  assert.equal(call.headers.Authorization, 'Bearer ' + config.upstream);
  assert.equal(call.headers['Idempotency-Key'], grant.requestId);
  const body = JSON.parse(call.body);
  assert.deepEqual(Object.keys(body), ['model', 'messages', 'stream', 'max_tokens']);
  assert.equal(call.headers['X-Ayrport-Maximum-Micros'], String(config.maximumMicros));
  assert.equal(body.model, config.model);
  assert.equal(body.max_tokens, 8192);
  for (const secret of [config.token, config.upstream, grant.revision, grant.requestId])
    assert.ok(!call.body.includes(secret));
});

test('denies repeated inference, tool calls, bad usage, redirects and truncated completions', async t => {
  const tool = completion();
  tool.choices[0].message.tool_calls = [{ name: 'shell' }];
  const truncated = completion();
  truncated.choices[0].finish_reason = 'length';
  const excess = completion();
  excess.usage = { prompt_tokens: 1, completion_tokens: 9000, total_tokens: 9001 };
  const answers = [Response.json(tool), Response.json(truncated), Response.json(excess),
    Response.redirect('https://other.invalid'), Response.json(completion())];
  let attempts = 0;
  const send = await serve(t, { run: async (_, __, infer) => { await infer(); return infer(); },
    dispatch: async () => answers[attempts++] });
  for (const _ of answers) assert.equal((await send(request())).status, 502);
  assert.equal(attempts, 5);
});

test('disconnect cancels upstream and concurrent work is denied', async t => {
  const started = Promise.withResolvers();
  const stopped = Promise.withResolvers();
  const send = await serve(t, { run, dispatch: async (_, { signal }) => {
    started.resolve();
    await once(signal, 'abort');
    stopped.resolve();
    throw Error('Cancelled');
  } });
  const controller = new AbortController();
  const work = send(request(), config.token, controller.signal);
  await started.promise;
  assert.equal((await send(request())).status, 429);
  controller.abort();
  await assert.rejects(work);
  await Promise.race([stopped.promise, delay(1500, null, { ref: false }).then(() => assert.fail())]);
});
