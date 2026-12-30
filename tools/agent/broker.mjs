import { timingSafeEqual } from 'node:crypto';
import { createServer } from 'node:http';
import { prepare, proposal, tokenLimit, outputLimit } from './contract.mjs';
import { runOpenCode } from './run.mjs';

const credential = token => typeof token === 'string' && /^[!-~]{32,256}$/.test(token);
export function configuration(env) {
  const { AYRPORT_BROKER_TOKEN: token, AYRPORT_PROVIDER_TOKEN: upstream,
    AYRPORT_PROVIDER_URL: url, AYRPORT_MODEL: model, AYRPORT_PROVIDER: provider } = env;
  const maximumMicros = Number(env.AYRPORT_MAXIMUM_MICROS);
  const endpoint = URL.parse(url);
  if (env.AYRPORT_BROKER_ENABLED !== 'true' || !credential(token) || !credential(upstream) || token === upstream
    || endpoint?.protocol !== 'https:' || endpoint.username || endpoint.password || endpoint.search || endpoint.hash
    || !provider || !/^[A-Za-z0-9][A-Za-z0-9_. -]{0,95}$/.test(provider)
    || !Number.isSafeInteger(maximumMicros) || maximumMicros <= 0 || String(maximumMicros) !== env.AYRPORT_MAXIMUM_MICROS
    || endpoint.href !== url || !model || !/^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$/.test(model))
    throw Error('Broker disabled or incorrectly configured');
  return { token, upstream, url, model, provider, maximumMicros };
}

const jsonType = value => /^application\/json(?:;\s*charset=utf-8)?$/i.test(value);
async function readJson(stream) {
  const chunks = [];
  let length = 0;
  for await (const chunk of stream) {
    length += chunk.length;
    if (length > 128 * 1024) throw Error('Too large');
    chunks.push(chunk);
  }
  return JSON.parse(new TextDecoder('utf8', { fatal: true }).decode(Buffer.concat(chunks)));
}

async function infer(grant, config, signal, dispatch) {
  signal.throwIfAborted();
  if (Date.now() >= grant.deadline) throw Error('Expired');
  const response = await dispatch(config.url, {
    method: 'POST', redirect: 'error', signal, body: grant.body,
    headers: { Authorization: 'Bearer ' + config.upstream, 'Content-Type': 'application/json',
      'Idempotency-Key': grant.requestId, 'X-Ayrport-Expires-At': new Date(grant.deadline).toISOString(),
      'X-Ayrport-Maximum-Tokens': String(tokenLimit), 'X-Ayrport-Provider': config.provider,
      'X-Ayrport-Maximum-Micros': String(config.maximumMicros) }
  });
  if (response.status !== 200 || !jsonType(response.headers.get('content-type'))) {
    await response.body?.cancel();
    throw Error('Provider failure');
  }
  const { choices, usage } = await readJson(response.body);
  const { prompt_tokens: inputTokens, completion_tokens: outputTokens, total_tokens: total } = usage;
  const message = choices?.[0]?.message;
  if (!Array.isArray(choices) || choices.length !== 1 || choices[0].finish_reason !== 'stop'
    || message?.role !== 'assistant' || typeof message.content !== 'string'
    || message.tool_calls || message.function_call || message.refusal
    || !Number.isSafeInteger(inputTokens) || !Number.isSafeInteger(outputTokens)
    || inputTokens <= 0 || outputTokens <= 0 || outputTokens > outputLimit
    || total !== inputTokens + outputTokens || total > tokenLimit) throw Error('Invalid completion');
  return { content: message.content, inputTokens, outputTokens };
}

// The API durably reserves spend before issuing a grant. The proxy must enforce durable
// idempotency across replicas. This local cache only rejects accidental immediate retries.
export function broker(config, { dispatch = fetch, run = runOpenCode } = {}) {
  const expected = Buffer.from('Bearer ' + config.token);
  const seen = new Map();
  let active = false;
  return createServer({ requestTimeout: 10_000, headersTimeout: 5_000 }, async (req, res) => {
    res.setHeader('Cache-Control', 'no-store');
    const finish = (status, data) => {
      if (!res.destroyed) res.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(data));
    };
    if (req.method !== 'POST' || req.url !== '/runs') return finish(404);
    const auth = Buffer.from(req.headers.authorization ?? '');
    if (req.headersDistinct.authorization?.length !== 1 || auth.length !== expected.length
      || !timingSafeEqual(auth, expected)) return finish(401);
    if (!jsonType(req.headers['content-type']) || req.headers['content-encoding']) return finish(415);
    if (active) return finish(429);

    active = true;
    const controller = new AbortController();
    const stop = () => controller.abort();
    res.once('close', stop);
    let timer = setTimeout(() => req.destroy(), 10_000);
    let failure = 400;
    try {
      const grant = prepare(await readJson(req), config);
      clearTimeout(timer);
      const now = Date.now();
      controller.signal.throwIfAborted();
      for (const [id, deadline] of seen) if (deadline <= now) seen.delete(id);
      if (seen.has(grant.requestId)) return finish(409);
      if (seen.size >= 4096) return finish(429);
      seen.set(grant.requestId, grant.deadline);
      timer = setTimeout(stop, grant.deadline - now);
      failure = 502;
      let used = false;
      const response = await run(grant.prompt, controller.signal, () => {
        if (used) throw Error('Grant already consumed');
        used = true;
        return infer(grant, config, controller.signal, dispatch);
      });
      if (!used || controller.signal.aborted || Date.now() >= grant.deadline) return finish(504);
      failure = 422;
      finish(200, proposal(grant, response));
    } catch {
      finish(controller.signal.aborted ? 504 : failure);
    } finally {
      clearTimeout(timer);
      stop();
      active = false;
    }
  });
}

if (import.meta.main) broker(configuration(process.env)).listen(Number(process.env.PORT ?? 8080));
