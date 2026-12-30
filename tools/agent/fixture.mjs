import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { broker, configuration } from './broker.mjs';

export const config = configuration({
  AYRPORT_BROKER_ENABLED: 'true', AYRPORT_BROKER_TOKEN: 'a'.repeat(32),
  AYRPORT_PROVIDER_TOKEN: 'b'.repeat(32), AYRPORT_MODEL: 'sample',
  AYRPORT_PROVIDER: 'Example', AYRPORT_MAXIMUM_MICROS: '15000',
  AYRPORT_PROVIDER_URL: 'https://proxy.invalid/v1/chat/completions'
});
export function request() {
  return {
    requestId: randomUUID(), revision: randomUUID(), releaseRevision: '1',
    expiresAt: new Date(Date.now() + 49000).toISOString(), brief: 'Improve the title',
    files: [{ path: 'src/main.js', text: '🌟', start: 10, end: 12 }], maximumTokens: 32768,
    provider: config.provider, model: config.model, maximumMicros: config.maximumMicros
  };
}
export const answer = { summary: 'New title', edits: [{ path: 'src/main.js', text: 'Stars' }] };
export function completion(data = answer) {
  return {
    choices: [{ message: { role: 'assistant', content: JSON.stringify(data) }, finish_reason: 'stop' }],
    usage: { prompt_tokens: 123, completion_tokens: 25, total_tokens: 148 }
  };
}
export async function serve(t, overrides) {
  const server = broker(config, overrides).listen(0, '127.0.0.1');
  await once(server, 'listening');
  t.after(() => server.close());
  return (body, token = config.token, signal) => fetch('http://127.0.0.1:' + server.address().port + '/runs', {
    method: 'POST', headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json; charset=utf-8' },
    body: JSON.stringify(body), signal
  });
}
