import assert from 'node:assert/strict';
import { test } from 'node:test';
import { proposal } from './proof.mjs';

const sessionID = 'ses_test';
const revision = 'draft-1';
const edit = { sessionID, revision, id: 'call1', tool: 'replace', path: 'main.js', text: 'lamp.on()' };
function fixture() {
  const stop = new AbortController();
  const sources = new Map([['main.js', 'lamp.off()'], ['private.md', 'other']]);
  const run = proposal({ sessionID, revision, sources, writable: ['main.js'], signal: stop.signal });
  return { run, stop, sources };
}

test('lost stream replays a tool receipt without overwriting a later edit', async () => {
  const {run, sources} = fixture();
  async function* model() {
    yield edit;
    yield { ...edit, id: 'call2', text: 'lamp.flash()' };
    throw Error('disconnected');
  }
  await assert.rejects(Array.fromAsync(run.consume(model())), /disconnected/);
  assert.deepEqual(await Array.fromAsync(run.consume([edit])), [{ id: edit.id, outcome: 'replayed' }]);
  assert.deepEqual(run.review(), [{ path: 'main.js', text: 'lamp.flash()' }]);
  assert.equal(sources.get('main.js'), 'lamp.off()');
  await assert.rejects(Array.fromAsync(run.consume([edit])), /stale/);
});

test('wrong session, stale revision, unrestricted tool and unrelated files fail closed', async () => {
  for (const update of [{sessionID:'other'}, {revision:'old'}, {tool:'publish'}, {path:'private.md'}, {path:'../main.js'}]) {
    const {run} = fixture();
    await assert.rejects(Array.fromAsync(run.consume([{...edit, ...update}])));
    assert.deepEqual(run.review(), []);
  }
});

test('reused ID with a different payload fails and cancellation discards the candidate', async () => {
  const {run, stop, sources} = fixture();
  await assert.rejects(Array.fromAsync(run.consume([edit, {...edit, text:'different'}])), /ID reused/);
  stop.abort();
  await assert.rejects(Array.fromAsync(run.consume([edit])), { name:'AbortError' });
  assert.throws(() => run.review(), { name:'AbortError' });
  assert.equal(sources.get('main.js'), 'lamp.off()');
});

test('compares to the admitted revision even when a collaborator changes the source map', async () => {
  const files = new Map([['main.js', 'lamp.off()'], ['style.css', 'body{}']]);
  const run = proposal({ sessionID, revision, sources: files, writable: files.keys(), signal: new AbortController().signal });
  await Array.fromAsync(run.consume([edit]));
  files.set('main.js', edit.text);
  files.set('style.css', 'body{color:red}');
  assert.deepEqual(run.review(), [{ path: 'main.js', text: edit.text }]);
});
