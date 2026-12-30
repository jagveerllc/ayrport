// Optional check for the disposable, network-disabled runner image. It deliberately
// never prompts a real provider or opens a listener.
import { strict as assert } from 'node:assert';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const directory = await mkdtemp(join(tmpdir(), 'ayrport-opencode-'));
try {
  process.env.HOME = directory;
  for (const key of ['XDG_CONFIG_HOME', 'XDG_DATA_HOME', 'XDG_CACHE_HOME', 'XDG_STATE_HOME'])
    process.env[key] = join(directory, key);
  process.chdir(directory);
  const { OpenCode } = await import('@opencode/sdk');
  const host = await OpenCode.create({
    config: { project: false, claude: false },
    instructions: { claude: false },
    models: { fetch: false },
    fs: { filewatcher: false },
    fetch: async () => { throw new Error('No outbound requests in the offline proof'); },
  });
  try {
    const session = await host.sessions.create({ location: { directory } });
    assert.ok(session.id);
    const { id } = await host.sessions.get({ sessionID: session.id });
    assert.equal(id, session.id);
    await host.sessions.interrupt({ sessionID: id });
    console.log('Embedded session opened, read and interrupted');
  } finally {
    await host.close();
  }
} finally {
  process.chdir(tmpdir());
  await rm(directory, {recursive: true, force: true});
}
