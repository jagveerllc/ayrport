// SPDX-License-Identifier: Apache-2.0
// Author-only local simulator. The preview server serves trusted project files on
// one loopback origin. Production must use Ayrport's per-launch origin isolation.
(async function () {
  'use strict';
  const frame = document.querySelector('iframe');
  const title = document.querySelector('h1');
  const dialog = document.querySelector('dialog');
  const el = id => document.getElementById(id);
  const notice = el('notice');
  const channel = 'ayrport.excerpt.v1';
  const origin = location.origin;
  const entry = new URL('../index.html', location.href);

  function fail() {
    frame.remove();
    document.querySelector('footer').hidden = true;
    notice.hidden = false;
    notice.textContent = 'This excerpt is unavailable. Open the story through the local preview tool.';
  }
  if (window !== window.parent || !['localhost', '127.0.0.1', '[::1]'].includes(location.hostname) || location.hash)
    return fail();
  let story, sample;
  try {
    const response = await fetch('../story.json');
    if (!response.ok) return fail();
    story = await response.json();
    const params = new URLSearchParams(location.search);
    if (params.getAll('excerpt').length > 1) return fail();
    sample = AyrportStories.findExcerpt(story, params.get('excerpt') ?? story.excerpts[0].slug);
  } catch {
    return fail();
  }

  const nonce = crypto.randomUUID();
  const slug = sample.slug;
  const progress = sample.durationSeconds ? ' · ' + sample.durationSeconds + 's' : '';
  let initialized = false, ready = false, paused = false, muted = true, ended = false;
  const send = (type, payload = {}) => frame.contentWindow?.postMessage({ channel, nonce, slug, type, payload }, origin);
  const isPaused = () => paused || ended || dialog.open || document.hidden;
  function update() {
    el('pause').disabled = el('sound').disabled = !ready || ended;
    el('replay').disabled = el('continue').disabled = !ready;
    el('pause').dataset.paused = paused;
    el('sound').dataset.muted = muted;
    el('pause').title = paused ? 'Resume' : 'Pause';
    el('sound').title = muted ? 'Unmute' : 'Mute';
    el('pause').setAttribute('aria-label', el('pause').title);
    el('sound').setAttribute('aria-label', el('sound').title);
    el('label').textContent = ended ? 'End of excerpt' : 'Excerpt' + progress;
  }
  function syncPlayback() {
    send(isPaused() ? 'pause' : 'resume');
    update();
  }
  title.textContent = sample.title;
  document.title = sample.title + ' · ' + story.title;
  frame.title = 'Excerpt · ' + sample.title;
  el('sound').hidden = !story.scenes.some(scene => sample.scenes.includes(scene.id) && scene.audio);
  el('replay').title = 'Replay';
  update();
  const timer = setTimeout(fail, 15000);
  window.addEventListener('message', event => {
    if (event.source !== frame.contentWindow || event.origin !== origin || event.data?.channel !== channel ||
        event.data.nonce !== nonce || event.data.slug !== slug) return;
    if (event.data.type === 'hello' && !initialized) {
      initialized = true;
      send('initialize', {
        paused: isPaused(), muted, reducedMotion: matchMedia('(prefers-reduced-motion: reduce)').matches
      });
    } else if (event.data.type === 'ready' && initialized && !ready) {
      clearTimeout(timer);
      ready = true;
      notice.hidden = true;
      update();
    } else if (event.data.type === 'finished' && ready) {
      ended = true;
      syncPlayback();
    }
  });
  el('pause').onclick = () => { paused = !paused; syncPlayback(); };
  el('sound').onclick = () => { muted = !muted; send('mute', { muted }); update(); };
  el('replay').onclick = () => {
    paused = ended = false;
    send('restart');
    syncPlayback();
  };
  document.addEventListener('visibilitychange', syncPlayback);

  function enter(continueFromHere) {
    // Only the previously validated, same-story route may be offered. The reader
    // resolves the slug again and loads the latest bookmark before any write.
    const destination = new URL(entry);
    if (continueFromHere) destination.hash = new URLSearchParams({ ayrport_continue: slug });
    if (dialog.open) dialog.close();
    location.assign(destination);
  }
  el('continue').onclick = async () => {
    // Deliberately defer even reading local progress until an explicit request.
    const state = await AyrportStories.open(story);
    if (!state.bookmark) return enter(true);
    const scene = story.scenes.find(item => item.id === state.bookmark.sceneId);
    el('saved').textContent = 'Saved at “' + scene.title + '”. Trying this scene keeps your existing bookmark until you choose to replace it.';
    dialog.showModal();
    syncPlayback();
  };
  el('resume').onclick = () => enter(false);
  el('try').onclick = () => enter(true);
  el('cancel').onclick = () => dialog.close();
  dialog.addEventListener('close', syncPlayback);

  const launch = new URL(entry);
  launch.hash = new URLSearchParams({ ayrport_excerpt: slug, excerpt_origin: origin, excerpt_nonce: nonce });
  frame.src = launch.href;
})();
