/* SPDX-License-Identifier: Apache-2.0
   Ayrport game SDK v2 for Godot Web exports: the callback adapter the add-on's GDScript (ayrport.gd) calls through
   JavaScriptBridge. Load it after ayrport.v2.js, in the page's <head>; the add-on's export plugin does both. */
(function (window) {
  'use strict';
  const subscriptions = new Map();
  let sequence = 0;
  const methods = {
    capabilities: (sdk) => sdk.capabilities(),
    getPlayer: (sdk) => sdk.player(),
    loadPreferences: (sdk) => sdk.preferences.load(),
    updatePreferences: (sdk, payload) => sdk.preferences.update(payload),
    loadSave: (sdk, payload) => sdk.saves.load(payload),
    save: (sdk, payload) => sdk.saves.save(payload),
    listSlots: (sdk) => sdk.saves.list(),
    deleteSave: (sdk, payload) => sdk.saves.delete(payload),
    submitScore: (sdk, payload) => sdk.scores.submit(payload),
    myScore: (sdk, payload) => sdk.scores.mine(payload),
    leaderboard: (sdk, payload) => sdk.scores.leaderboard(payload),
    unlockAchievement: (sdk, payload) => sdk.achievements.unlock(payload.achievement),
    listAchievements: (sdk) => sdk.achievements.list(),
    createRoom: (sdk) => sdk.multiplayer.create(),
    joinRoom: (sdk, payload) => sdk.multiplayer.join(payload),
    readRoom: (sdk, payload) => sdk.multiplayer.read(payload),
    sendMessage: (sdk, payload) => sdk.multiplayer.send(payload),
    leaveRoom: (sdk, payload) => sdk.multiplayer.leave(payload),
    getInvitation: (sdk) => sdk.multiplayer.invitation(),
    inviteToRoom: (sdk, payload) => sdk.multiplayer.invite(payload),
    realtimeConnect: (sdk, payload) => sdk.multiplayer.connect(payload),
    realtimeSend: (sdk, payload) => sdk.multiplayer.broadcast(payload.data),
    realtimeDisconnect: (sdk) => sdk.multiplayer.disconnect(),
  };
  const failure = (code, message) => Object.assign(new Error(message), { code });
  const sdk = () => (window.Ayrport && window.Ayrport.version === 2 ? window.Ayrport : null);

  // The engine's own download (index.wasm and index.pck), as Godot's default HTML shell shows it in its
  // <progress id="status-progress">, becomes the player's loading bar. Another shell without it reports nothing.
  function followEngineDownload() {
    const progress = window.document.getElementById('status-progress');
    const status = window.document.getElementById('status');
    if (!progress || !status || typeof window.MutationObserver !== 'function') return;
    const report = () => {
      const value = Number(progress.getAttribute('value'));
      const max = Number(progress.getAttribute('max'));
      if (max > 0 && value >= 0) sdk()?.game.loadingProgress(value / max);
    };
    const download = new window.MutationObserver(report);
    download.observe(progress, { attributes: true, attributeFilter: ['value', 'max'] });
    // The shell removes its status overlay once the engine has started.
    const started = new window.MutationObserver(() => {
      if (status.isConnected) return;
      download.disconnect();
      started.disconnect();
    });
    started.observe(status.parentNode, { childList: true });
    sdk()?.game.loadingProgress(0);
  }
  if (window.document) {
    if (window.document.readyState === 'loading')
      window.document.addEventListener('DOMContentLoaded', followEngineDownload, { once: true });
    else followEngineDownload();
  }

  window.AyrportGodotV2 = Object.freeze({
    gamelet: sdk()?.game?.gamelet ?? '',
    request(id, method, payloadJson, callback) {
      // Always defer, even on validation errors: GDScript must await its signal first.
      Promise.resolve().then(() => {
        if (!sdk()) throw failure('unavailable', 'Ayrport v2 is not loaded.');
        if (!Object.hasOwn(methods, method))
          throw failure('unsupported-method', 'Unsupported Ayrport operation.');
        const payload = JSON.parse(payloadJson);
        if (!payload || typeof payload !== 'object' || Array.isArray(payload))
          throw failure('invalid-request', 'Payload must be a JSON object.');
        return methods[method](sdk(), payload);
      }).then(
        (result) => callback(JSON.stringify({ id, ok: true, result: result ?? null })),
        (error) => callback(JSON.stringify({ id, ok: false, error: {
          code: error.code || 'invalid-request', message: error.message || 'Request failed.',
        } })),
      );
    },
    loadingProgress(fraction) {
      try { return sdk()?.game.loadingProgress(Number(fraction)) ?? false; } catch { return false; }
    },
    ready() {
      return sdk()?.game.ready() ?? false;
    },
    subscribe(callback) {
      if (!sdk()) return 0;
      const id = ++sequence;
      const offMessage = sdk().multiplayer.onMessage((data) =>
        callback(JSON.stringify({ event: 'multiplayer.message', data })));
      const offDisconnect = sdk().multiplayer.onDisconnect((data) =>
        callback(JSON.stringify({ event: 'multiplayer.disconnected', data })));
      subscriptions.set(id, () => { offMessage(); offDisconnect(); });
      return id;
    },
    unsubscribe(id) {
      subscriptions.get(id)?.();
      subscriptions.delete(id);
    },
  });
})(window);
