// An invocation owns its session and candidate. No write here touches the working tree.
// The in-memory receipt cache is scoped to one process. Durable admission belongs to the API.
export function proposal({ sessionID, revision, sources, writable, signal }) {
  const baseline = new Map(sources);
  const candidate = new Map(baseline);
  const files = new Set(writable);
  const receipts = new Map();
  let finished = false;
  for (const path of files) {
    if (!candidate.has(path) || !/^[a-z0-9_-][a-z0-9_.-]*(\/[a-z0-9_-][a-z0-9_.-]*)*$/i.test(path)) {
      throw new Error('invalid selection');
    }
  }

  function accept(event) {
    signal.throwIfAborted();
    if (finished || event.sessionID !== sessionID || event.revision !== revision)
      throw new Error('stale or unrelated proposal');
    const { id, tool, path, text } = event;
    if (typeof id !== 'string' || !id || id.length > 128 || tool !== 'replace' || !files.has(path) ||
        typeof text !== 'string' || Buffer.byteLength(text) > 65536) throw new Error('outside approved scope');
    const prior = receipts.get(id);
    if (prior) {
      if (prior.path !== path || prior.text !== text) throw new Error('tool ID reused');
      return 'replayed';
    }
    if (receipts.size >= 32) throw new Error('too many edits');
    receipts.set(id, { path, text });
    candidate.set(path, text);
    return 'staged';
  }

  return {
    async *consume(stream) {
      for await (const event of stream) {
        const outcome = accept(event);
        // Only the normalized status crosses this boundary.
        yield { id: event.id, outcome };
      }
    },
    review() {
      signal.throwIfAborted();
      if (finished) throw new Error('proposal closed');
      finished = true;
      return [...files].filter(path => candidate.get(path) !== baseline.get(path))
        .map(path => ({ path, text: candidate.get(path) }));
    },
  };
}
