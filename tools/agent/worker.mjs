// Single-use process. No project or credentials. The only external capability is the
// parent's one-shot IPC callback, which cannot accept a model, headers, URL or prompt.
import { once } from 'node:events';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { outputLimit, tokenLimit } from './contract.mjs';

import fs from "node:fs";
import { registerHooks, syncBuiltinESMExports } from "node:module";
// Native realpath checks only the requested directory, without enumerating ancestors.
const nativeRealpath = fs.realpath.native;
fs.realpath = (path, ...args) => {
  // SDK configuration discovery expects invisible paths to look absent.
  if (!process.permission.has('fs.read', path)) {
    const error = Object.assign(Error('Missing'), { code: 'ENOENT', syscall: 'realpath', path });
    return process.nextTick(args.at(-1), error);
  }
  return nativeRealpath(path, ...args);
};
syncBuiltinESMExports();
registerHooks({
  resolve(specifier, context, next) {
    if (specifier === "node:sqlite" && context.parentURL?.endsWith("/@effect/sql-sqlite-node/dist/SqliteClient.js"))
      return { url: new URL("./sqlite.mjs", import.meta.url).href, shortCircuit: true };
    return next(specifier, context);
  }
});

const endpoint = 'https://broker.invalid/v1';
const model = { providerID: 'ayrport', id: 'studio' };
const config = {
  automations: false,
  snapshots: false,
  permissions: [{ action: '*', resource: '*', effect: 'deny' }],
  providers: {
    ayrport: {
      package: '@opencode/ai/providers/openai-compatible',
      settings: { baseURL: endpoint, apiKey: 'unused' },
      models: { studio: { capabilities: { tools: false }, limit: { context: tokenLimit, output: outputLimit } } }
    }
  }
};

// Convert only the already validated text completion to the OpenCode streaming format.
function stream({ content, inputTokens, outputTokens }) {
  const common = { id: 'completion', object: 'chat.completion.chunk', created: 1, model: 'studio' };
  const chunk = data => 'data: ' + JSON.stringify({ ...common, ...data }) + '\n\n';
  return new Response(
    chunk({ choices: [{ index: 0, delta: { role: 'assistant', content }, finish_reason: null }] })
    + chunk({ choices: [{ index: 0, delta: {}, finish_reason: 'stop' }],
      usage: { prompt_tokens: inputTokens, completion_tokens: outputTokens, total_tokens: inputTokens + outputTokens } })
    + 'data: [DONE]\n\n', { headers: { 'Content-Type': 'text/event-stream' } });
}

async function generate(prompt) {
  const { OpenCode } = await import('@opencode/sdk');
  let consumed = false;
  const host = await OpenCode.create({
    config: { project: false, claude: false, content: JSON.stringify(config) },
    instructions: { claude: false }, fs: { filewatcher: false, fff: false },
    models: { fetch: false, snapshot: false }, events: { persist: false }, plugins: [],
    fetch: async (input, init) => {
      const request = new Request(input, init);
      // Includes blocking the SDK's automatic local provider discovery.
      if (consumed || request.url !== endpoint + '/chat/completions' || request.method !== 'POST')
        return new Response(null, { status: 403 });
      const body = await request.json();
      if (body.model !== model.id || body.tools || body.messages?.length !== 1
        || body.messages[0].role !== 'user' || body.messages[0].content !== prompt)
        return new Response(null, { status: 403 });
      consumed = true;
      const reply = once(process, 'message');
      process.send('generate');
      return stream((await reply)[0]);
    }
  });
  try {
    // OpenCode registers providers asynchronously under its global config location.
    const location = { directory: join(process.env.XDG_CONFIG_HOME, 'opencode') };
    for (let i = 0; i < 100; ++i) {
      const models = await host.model.list({ location });
      if (models.data.some(m => m.id === model.id && m.providerID === model.providerID))
        return await host.experimental.generate.text({ prompt, model });
      await delay(50);
    }
    throw Error('Model unavailable');
  } finally {
    await host.close();
  }
}

const [prompt] = await once(process, 'message');
const result = await generate(prompt);
process.send(result, () => process.disconnect());
