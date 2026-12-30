import { fork } from 'node:child_process';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

export async function runOpenCode(prompt, signal, infer) {
  const home = await mkdtemp(join(tmpdir(), 'ayrport-agent-'));
  try {
    signal.throwIfAborted();
    return await new Promise((resolve, reject) => {
      const child = fork(new URL('worker.mjs', import.meta.url), [], {
        cwd: home,
        env: { HOME: home, TMPDIR: home, XDG_CONFIG_HOME: home,
          XDG_DATA_HOME: home, XDG_CACHE_HOME: home, XDG_STATE_HOME: home },
        execArgv: ['--permission', '--allow-fs-read=' + import.meta.dirname,
          '--allow-fs-read=' + home, '--allow-fs-write=' + home, '--max-old-space-size=512'],
        stdio: ['ignore', 'ignore', 'ignore', 'ipc']
      });
      let requested = false, result, confirmed = false;
      const kill = () => child.kill('SIGKILL');
      signal.addEventListener('abort', kill, { once: true });
      child.on('error', kill);
      child.on('message', async message => {
        if (message === 'generate' && !requested) {
          requested = true;
          try {
            result = await infer();
            if (!signal.aborted) child.send(result);
          } catch {
            kill();
          }
        } else if (result && message?.text === result.content && !confirmed) confirmed = true;
        else kill();
      });
      child.once('close', code => {
        signal.removeEventListener('abort', kill);
        if (code === 0 && confirmed && !signal.aborted) resolve(result);
        else reject(Error('OpenCode failed'));
      });
      child.send(prompt);
    });
  } finally {
    await rm(home, { recursive: true, force: true });
  }
}
