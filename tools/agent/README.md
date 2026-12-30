# Offline agent checks

Run `node --test proof.test.mjs` on Node 24 without dependencies. The mock model streams normalized tool events against an in-memory snapshot. Only explicitly selected text files may change. Interruptions, stale session or revision IDs, duplicate tool calls and concurrent edits are covered. The caller must still compare both stored revisions before applying a reviewed diff. The proof never writes a user's project.

The separate `sdk-smoke.mjs` uses the pinned OpenCode 2.7.0 in-process host. Build a disposable image with `npm ci --ignore-scripts --legacy-peer-deps`. Inside a network-disabled sandbox with no credentials, a clean environment, writable temporary storage and no mounted project, run `npm run sdk`. The smoke check opens, retrieves and interrupts an empty session and closes the host. It does not authorize any model request. A failed or skipped SDK check blocks hosted activation.

Before enabling hosted runs, test a real provider through the internal broker with scoped consent, durable admission and charge receipts, process isolation and bounded tools. The per-process replay cache is only a test of the event protocol.
