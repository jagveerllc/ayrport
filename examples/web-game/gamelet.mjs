// A silent, timed round in the existing game. The SDK has checked the fragment
// route. Only the embedding window at that exact origin can control this round.
export function playChallenge(host, slug, reset, pauseInput) {
  const route = new URLSearchParams(host.location.hash.slice(1));
  const origin = route.get('ayrport_origin');
  const nonce = route.get('ayrport_nonce');
  const type = 'ayrport.gamelet.v1';
  const send = (event, payload = {}) => host.parent.postMessage({ type, event, nonce, payload }, origin);
  if (slug !== 'quick-catch') {
    send('error');
    return null;
  }

  let ready = false, started = false, ended = false;
  let timer = null, deadline = 0, remaining = 20000;

  function pause() {
    pauseInput(true);
    if (timer === null) return;
    remaining = Math.max(0, deadline - host.performance.now());
    host.clearTimeout(timer);
    timer = null;
  }
  function resume() {
    if (timer !== null || ended) return;
    if (!started) send('started');
    started = true;
    pauseInput(false);
    deadline = host.performance.now() + remaining;
    timer = host.setTimeout(() => finish('timeout'), remaining);
  }
  function finish(outcome) {
    if (timer === null || ended) return;
    pause();
    ended = true;
    send('completed', { outcome: remaining > 0 ? outcome : 'timeout' });
  }
  function receive({ origin: sender, source, data }) {
    if (source !== host.parent || sender !== origin || data?.type !== type || data.nonce !== nonce) return;
    if (data.event === 'dispose') {
      pause();
      host.removeEventListener('message', receive);
    } else if ((!ready && data.event === 'initialize') || (ready && data.event === 'restart')) {
      pause();
      reset();
      ready = true;
      ended = started = false;
      remaining = 20000;
      send('ready', { audio: false });
      if (data.payload?.paused === true) pause();
      else resume();
    } else if (ready && data.event === 'pause') pause();
    else if (ready && data.event === 'resume') resume();
  }

  host.addEventListener('message', receive);
  return { active: () => timer !== null, win: () => finish('won') };
}
