// Ayrport game SDK · Copyright (C) 2026 The Ayrport Authors · SPDX-License-Identifier: Apache-2.0
(() => {
  'use strict';
  const canvas = document.querySelector('canvas');
  const menu = document.querySelector('nav');
  const status = document.querySelector('output');
  const { project, demo, standalone } = JSON.parse(document.getElementById('game').textContent);
  const args = new URLSearchParams(location.hash.slice(1));
  const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
  const route = args.get('ayrport_gamelet');
  let game,
    completed = false,
    paused = false,
    muted = true,
    disposed = false;
  function stop() {
    game?.dispose();
    game = undefined;
  }
  function close() {
    disposed = true;
    stop();
  }
  addEventListener('pagehide', close, { once: true });
  function mount(challenge, options) {
    stop();
    completed = false;
    game = globalThis.startKit(canvas, challenge ? demo : project, {
      challenge,
      paused,
      muted,
      reducedMotion,
      ...options,
    });
    canvas.focus({ preventScroll: true });
  }

  // A challenge never loads the full-game SDK or restores a saved session.
  if (args.has('ayrport_gamelet') || standalone) {
    menu.remove();
    const host = args.get('ayrport_origin');
    const nonce = args.get('ayrport_nonce');
    if (
      !demo ||
      demo.challenge.slug !== route ||
      parent === window ||
      !nonce ||
      nonce.length > 256 ||
      !['ayrport_origin', 'ayrport_nonce', 'ayrport_gamelet'].every(
        (k) => args.getAll(k).length === 1
      ) ||
      !/^https?:\/\//.test(host) ||
      new URL(host).origin !== host
    )
      return;
    const type = 'ayrport.gamelet.v1';
    let started = false;
    let output = globalThis.AudioContext ? 'blocked' : 'silent';
    const send = (event, payload = {}) => parent.postMessage({ type, nonce, event, payload }, host);
    function reportAudio() {
      send('audioState', { state: muted ? 'muted' : output });
    }
    function onAudioChange(state) {
      // Pausing releases the context. The next game input can unlock a fresh one.
      const next =
        state === 'running'
          ? 'playing'
          : state === 'closed' || state === 'unavailable'
            ? 'silent'
            : 'blocked';
      if (disposed || next === output) return;
      output = next;
      if (!muted) reportAudio();
    }
    function finish(result) {
      if (completed || disposed || !started) return;
      completed = true;
      const outcome = result.won ? 'won' : 'lost';
      send('result', { outcome });
      send('completed', { outcome });
    }
    function resume() {
      if (completed) return;
      paused = false;
      game.pause(false);
      if (!started) {
        started = true;
        send('started');
      }
    }
    addEventListener('message', function receive(e) {
      const m = e.data;
      if (
        disposed ||
        e.origin !== host ||
        e.source !== parent ||
        m?.type !== type ||
        m.nonce !== nonce
      )
        return;
      const { event, payload } = m;
      if (event === 'dispose') {
        close();
        removeEventListener('message', receive);
      } else if (event === 'initialize' && !game) {
        paused = true;
        muted = payload?.muted !== false;
        try {
          mount(true, {
            onFinish: finish,
            onAudioChange,
            onSave: () => {},
            reducedMotion: reducedMotion || !!payload?.reducedMotion,
          });
          send('ready');
          // Explore waits for the sound state before it can preload the next card.
          reportAudio();
          if (!payload?.paused) resume();
        } catch {
          send('error');
          close();
        }
      } else if (game) {
        if (event === 'pause') {
          game.pause(true);
          paused = true;
        }
        if (event === 'resume') resume();
        if (event === 'restart') {
          completed = started = false;
          game.restart();
          if (!paused) resume();
        }
        if (event === 'mute' && typeof payload?.muted === 'boolean') {
          muted = payload.muted;
          game.mute(muted);
          reportAudio();
        }
      }
    });
    return;
  }
  if (args.has('ayrport_excerpt') || args.has('excerpt_nonce') || args.has('excerpt_origin'))
    return;

  // The normal game and its practice round share a canvas. Only full gameplay can save.
  // Guests have one device slot. The same slot powers Continue for signed-in players.
  const slot = 'autosave';
  let progress,
    revision = null,
    service,
    queue = Promise.resolve(),
    inDemo = false;
  const warn = () => {
    service = null;
    status.textContent = 'Saving unavailable. New progress lasts only for this session.';
  };
  function save(value) {
    if (inDemo || disposed) return;
    progress = structuredClone(value);
    const snapshot = progress;
    queue = queue
      .then(async () => {
        if (!service) return;
        const saved = await service.saves.save({
          slot,
          data: snapshot,
          expectedRevision: revision,
          requestKey: 'kit_' + crypto.randomUUID(),
        });
        revision = saved.revision;
      })
      .catch(warn);
  }
  function play() {
    paused = false;
    document.querySelector('#pause').textContent = 'Pause';
    mount(inDemo, {
      progress: inDemo ? undefined : progress,
      onSave: inDemo ? () => {} : save,
      onFinish: (result) => {
        status.textContent = result.won ? 'Completed!' : 'Try another run.';
      },
    });
  }
  async function launch() {
    if (disposed) return;
    if (self !== parent && args.has('ayrport_nonce')) {
      try {
        const sdk = globalThis.Ayrport;
        const { canSave, canAutosaveLocally } = await sdk.capabilities();
        if (canSave || canAutosaveLocally) {
          const saved = await sdk.saves.load({ slot });
          revision = saved?.revision ?? null;
          progress = saved?.data;
          service = sdk;
        }
      } catch {
        warn();
      }
    }
    if (disposed) return;
    const toggle = document.querySelector('#challenge');
    if (!demo) toggle.remove();
    else
      toggle.onclick = () => {
        inDemo = !inDemo;
        toggle.textContent = inDemo ? 'Full game' : 'Challenge';
        status.textContent = inDemo ? demo.challenge.objective : '';
        play();
      };
    document.querySelector('#pause').onclick = (e) => {
      paused = !paused;
      game.pause(paused);
      e.target.textContent = paused ? 'Resume' : 'Pause';
      if (!paused) canvas.focus();
    };
    document.querySelector('#restart').onclick = () => {
      game.restart();
      game.pause(paused);
      canvas.focus();
    };
    document.querySelector('#sound').onclick = (e) => {
      muted = !muted;
      game.mute(muted);
      e.target.textContent = muted ? 'Sound on' : 'Mute';
      canvas.focus();
    };
    menu.hidden = false;
    play();
    globalThis.Ayrport?.game.ready();
  }
  const sdk = document.createElement('script');
  sdk.src = 'ayrport.v2.js';
  sdk.onload = sdk.onerror = launch;
  document.head.append(sdk);
})();
