// SPDX-License-Identifier: Apache-2.0
// Ayrport full reader, isolated excerpt and trusted loopback simulator.
(function (window) {
  'use strict';

  const channel = 'ayrport.excerpt.v1';
  const slot = 'autosave';
  const invalid = () => new Error('This story link is unavailable.');
  const local = () => ['127.0.0.1', 'localhost', '[::1]'].includes(window.location.hostname);
  const slug = value => typeof value === 'string' && value.length <= 64 && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(value);

  // Some local development origins support getRandomValues but lack randomUUID.
  function requestKey() {
    if (window.crypto.randomUUID) return window.crypto.randomUUID();
    const bytes = window.crypto.getRandomValues(new Uint8Array(16));
    return Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join('');
  }

  function findExcerpt(story, id) {
    if (!slug(id)) throw invalid();
    const matches = story.excerpts?.filter(item => item.slug === id);
    const sample = matches?.[0];
    if (matches?.length !== 1 || !slug(sample.routeId) ||
        !Array.isArray(sample.scenes) || !sample.scenes.length ||
        ![sample.routeId, ...sample.scenes].every(scene => slug(scene) && story.scenes.filter(item => item.id === scene).length === 1))
      throw invalid();
    return sample;
  }

  function single(params, key) {
    if (params.getAll(key).length !== 1) throw invalid();
    return params.get(key);
  }

  // The host either supplies a fragment or bootstraps the isolated origin's
  // sessionStorage. Full and excerpt credentials are deliberately disjoint.
  function trustedOrigin(origin) {
    try {
      const url = new URL(origin);
      const loopback = ['localhost', '127.0.0.1', '[::1]', 'lvh.me'].includes(url.hostname) ||
        url.hostname.endsWith('.localhost') || url.hostname.endsWith('.lvh.me');
      return url.origin === origin &&
        (url.protocol === 'https:' || (url.protocol === 'http:' && loopback));
    } catch {
      return false;
    }
  }

  const validNonce = value => typeof value === 'string' && /^[A-Za-z0-9_-]{16,128}$/.test(value);
  function hostCredentials(params) {
    if (window.parent === window) return null;
    try {
      const supplied = params.has('ayrport_origin') || params.has('ayrport_nonce');
      const origin = supplied ? single(params, 'ayrport_origin') : window.sessionStorage.getItem('ayrport.bridge.v1.origin');
      const nonce = supplied ? single(params, 'ayrport_nonce') : window.sessionStorage.getItem('ayrport.bridge.v1.nonce');
      return trustedOrigin(origin) && validNonce(nonce) ? { origin, nonce } : null;
    } catch {
      return null;
    }
  }

  function commands(host, onCommand) {
    if (!host || !onCommand) return () => {};
    function receive(event) {
      const msg = event.data;
      if (event.source !== window.parent || event.origin !== host.origin ||
          msg?.protocol !== 'ayrport.bridge' || msg.version !== 2 || msg.nonce !== host.nonce) return;
      if (msg.type === 'invalidate') return onCommand({type:'dispose'});
      if (msg.type !== 'event' || msg.event !== 'story.control') return;
      const {type, rate} = msg.data || {};
      if (type === 'speed' && [.5, .75, 1, 1.25, 1.5, 1.75, 2].includes(rate)) {
        onCommand({type, rate});
      } else if (['pause', 'resume', 'restart', 'listen', 'dispose'].includes(type)) {
        onCommand({type});
      }
    }
    window.addEventListener('message', receive);
    return () => window.removeEventListener('message', receive);
  }

  // Choose this isolated path *before* accessing the full SDK or any save store.
  function sampleSession(story, params, { onCommand, onStatus }) {
    const excerpt = findExcerpt(story, single(params, 'ayrport_excerpt'));
    const origin = single(params, 'excerpt_origin');
    const nonce = single(params, 'excerpt_nonce');
    if (window.parent === window || !trustedOrigin(origin) || !validNonce(nonce) || params.size !== 3 ||
        (local() && origin !== window.location.origin)) throw invalid();

    return new Promise((resolve, reject) => {
      let initialized = false;
      let ended = false;
      let disposed = false;
      const send = type => {
        if (!disposed) window.parent.postMessage({ channel, nonce, type, slug: excerpt.slug }, origin);
      };
      const ignore = async () => null;
      const session = {
        mode: 'excerpt', state: 'excerpt', excerpt, routeId: null, bookmark: null,
        paused: true, muted: true, reducedMotion: false, protected: true,
        save: ignore, adopt: ignore, retry: ignore, resolveConflict: ignore,
        ready: () => send('ready'), started: () => send('started'),
        finished() {
          if (!ended) send('finished');
          ended = true;
        },
        dispose() {
          disposed = true;
          window.clearTimeout(timeout);
          window.removeEventListener('message', receive);
        }
      };
      const timeout = window.setTimeout(() => { session.dispose(); reject(invalid()); }, 10000);
      function receive(event) {
        if (event.source !== window.parent || event.origin !== origin ||
            event.data?.channel !== channel || event.data.nonce !== nonce || event.data.slug !== excerpt.slug) return;
        const { type, payload } = event.data;
        if (!initialized) {
          if (type !== 'initialize' || !['paused', 'muted', 'reducedMotion'].every(key => typeof payload?.[key] === 'boolean')) return;
          initialized = true;
          window.clearTimeout(timeout);
          session.paused = payload.paused;
          session.muted = payload.muted;
          session.reducedMotion = payload.reducedMotion;
          onStatus?.({ state: session.state });
          resolve(session);
          return;
        }
        switch (type) {
          case 'pause': session.paused = true; break;
          case 'resume': session.paused = false; break;
          case 'restart': ended = false; break;
          case 'mute':
            if (typeof payload?.muted !== 'boolean') return;
            session.muted = payload.muted;
            break;
          case 'dispose': session.dispose(); break;
          default: return;
        }
        onCommand?.({ type, paused: session.paused, muted: session.muted, reducedMotion: session.reducedMotion });
      }
      window.addEventListener('message', receive);
      send('hello');
    });
  }

  // A local author preview can persist on this device. Never use the frame's own
  // ephemeral localStorage as a fallback for a failed Ayrport save.
  function localStore(id) {
    const key = 'ayrport.story.v1.' + id;
    const read = () => {
      const raw = window.localStorage.getItem(key);
      if (raw === null) return null;
      const record = JSON.parse(raw);
      if (typeof record?.revision !== 'string' || !record.revision) throw invalid();
      return record;
    };
    return {
      load: read,
      save(request) {
        const write = () => {
          const previous = read();
          if (previous?.revision === request.requestKey) return previous;
          if ((previous?.revision ?? null) !== request.expectedRevision)
            throw Object.assign(new Error('Bookmark changed.'), { code: 'conflict' });
          const saved = { revision: request.requestKey, data: request.data };
          window.localStorage.setItem(key, JSON.stringify(saved));
          return saved;
        };
        return window.navigator?.locks?.request ? window.navigator.locks.request(key, write) : write();
      }
    };
  }

  // Check every step against this edition. Never trust a bookmark to supply
  // text, media or an arbitrary destination. Older linear saves omit the trail.
  function checkpoint(story, progress) {
    const scenes = new Map(story.scenes.map(s => [s.id, s]));
    const resolve = id => scenes.get(id) ?? scenes.get(story.migrations?.[id]);
    const scene = resolve(progress?.sceneId);
    if (!scene) throw invalid();
    if (['revealed', 'completed'].some(field => progress[field] !== undefined && typeof progress[field] !== 'boolean'))
      throw invalid();
    if (progress.offsetSeconds !== undefined && (!Number.isFinite(progress.offsetSeconds) || progress.offsetSeconds < 0))
      throw invalid();
    const list = (values, limit) => {
      if (values === undefined) return [];
      if (!Array.isArray(values) || values.length > limit || !values.every(slug)) throw invalid();
      return values;
    };
    const history = list(progress.history, scenes.size).map(id => resolve(id)?.id);
    const choiceIds = list(progress.choiceIds, history.length);
    if (new Set([...history, scene.id]).size !== history.length + 1) throw invalid();
    let cursor = 0;
    for (let i = 0; i < history.length; ++i) {
      const step = scenes.get(history[i]);
      if (!step) throw invalid();
      const selected = step.choices ? choiceIds[cursor++] : null;
      const destination = step.choices
        ? step.choices.find(option => option.id === selected)?.next
        : step.next;
      if (destination !== (history[i + 1] ?? scene.id)) throw invalid();
    }
    if (cursor !== choiceIds.length) throw invalid();
    const inspected = list(progress.inspected, 16).filter(id => scene.hotspots?.some(point => point.id === id));
    const paragraph = scene.paragraphIds?.includes(progress.paragraphId)
      ? progress.paragraphId : scene.paragraphIds?.[0];
    return Object.freeze({
      formatVersion: 1, storyId: story.id, sceneId: scene.id, sceneTitle: scene.title, chapterId: scene.chapterId || scene.id,
      ...(paragraph && { paragraphId: paragraph }),
      history: Object.freeze(history), choiceIds: Object.freeze([...choiceIds]), inspected: Object.freeze(inspected),
      revealed: progress.revealed === true, completed: progress.completed === true,
      ...(Number.isSafeInteger(progress.updatedAt) && { updatedAt: progress.updatedAt }),
      offsetSeconds: progress.offsetSeconds ?? 0,
    });
  }

  async function fullSession(story, routeId, { onStatus, onCommand }, host) {
    const framed = window.parent !== window;
    const sdk = framed ? window.Ayrport : null;
    let store = null;
    let cloud = false;
    let revision = null;
    let pending = null;
    let inFlight = null;
    let request = null;
    const session = {
      mode: 'full', state: 'loading', bookmark: null, routeId, protected: false,
      excerpt: null, paused: false, muted: false, reducedMotion: false,
      ready({playbackSpeed = false} = {}) {
        // Older and custom readers retain their own controls. This opt-in arrives
        // before ready so a saved speed can take effect before the first Listen.
        if (playbackSpeed && host && onCommand) window.parent.postMessage({
          protocol: 'ayrport.bridge', version: 2, type: 'lifecycle', event: 'storySpeed', nonce: host.nonce
        }, host.origin);
        sdk?.game.ready();
      },
      started() {}, finished() {},
      dispose: commands(host, onCommand),
      protect() {
        if (session.bookmark && !pending && !request && store) {
          session.protected = true;
          status('protected');
        }
      },
      async save(progress) {
        if (!store || session.protected) return null;
        pending = checkpoint(story, { ...progress, updatedAt: Date.now() });
        if (session.state === 'conflict' || session.state === 'failed') return null;
        return flush();
      },
      async adopt(progress) {
        if (!session.protected) return null;
        session.protected = false;
        session.recovered = false;
        return session.save(progress);
      },
      async retry() {
        if (session.state !== 'failed' || !request) return null;
        return flush();
      },
      async resolveConflict(choice) {
        if (session.state !== 'conflict') return null;
        if (choice === 'local') return flush();
        if (choice !== 'remote') return null;
        pending = null;
        session.protected = !!session.recovered;
        status(session.protected ? 'protected' : confirmed());
        return session.bookmark;
      }
    };
    function status(state, error) {
      session.state = state;
      onStatus?.({ state, error, bookmark: session.bookmark, local: pending, remote: session.bookmark });
    }
    const confirmed = () => session.preview ? 'preview' : cloud ? (session.bookmark ? 'saved' : 'cloud') : 'device';
    async function load() {
      const record = await store.load({ slot });
      session.recovered = false;
      if (record === null) {
        session.bookmark = null;
        revision = null;
        return;
      }
      // Unknown formats or retired anchors must survive a launch by an older reader.
      if (record?.data?.formatVersion !== 1 || record.data.storyId !== story.id ||
          typeof record.revision !== 'string' || !record.revision) throw invalid();
      try {
        session.bookmark = checkpoint(story, record.data);
      } catch (error) {
        // A retired scene or changed branch can still have a surviving chapter.
        // Keep the old record intact until the reader adopts a new place.
        const chapter = record.data.chapterId;
        if (!slug(chapter)) throw error;
        const scene = story.scenes.find(s => (s.chapterId || s.id) === chapter) || story.scenes[0];
        session.bookmark = checkpoint(story, { sceneId: scene.id });
        session.recovered = true;
      }
      revision = record.revision;
    }
    function flush() {
      if (!inFlight) inFlight = drain().finally(() => { inFlight = null; });
      return inFlight;
    }
    async function drain() {
      while (pending || request) {
        if (!request) {
          request = { slot, data: pending, expectedRevision: revision, requestKey: requestKey() };
          pending = null;
        }
        status('saving');
        try {
          const response = await store.save(request);
          if (typeof response?.revision !== 'string' || !response.revision) throw invalid();
          revision = response.revision;
          session.bookmark = request.data;
          request = null;
        } catch (error) {
          if (error?.code === 'conflict') {
            pending ??= request.data;
            request = null;
            try {
              await load();
              status('conflict');
            } catch {
              store = null;
              status('unavailable');
            }
          } else {
            // Retry the identical key, revision and data before newer progress.
            status('failed', error?.code);
          }
          return null;
        }
      }
      status(confirmed());
      return session.bookmark;
    }

    sdk?.game.loadingProgress(0.1);
    try {
      if (sdk) {
        const caps = await sdk.capabilities();
        session.preview = caps.preview === true;
        cloud = !session.preview && caps.canSave === true;
        if (cloud || caps.canAutosaveLocally === true) store = sdk.saves;
      } else if (!framed && (local() || window.location.protocol === 'file:')) {
        store = localStore(story.id);
      }
      if (!window.crypto?.randomUUID && !window.crypto?.getRandomValues) store = null;
      if (store) await load();
    } catch {
      store = null;
    }
    session.protected = !!((routeId || session.recovered) && session.bookmark);
    status(!store ? 'unavailable' : session.protected ? 'protected' : confirmed());
    return session;
  }

  async function open(story, options = {}) {
    const params = new URLSearchParams(window.location.hash.slice(1));
    if (!slug(story.id) || params.has('ayrport_gamelet')) throw invalid();
    if (params.has('ayrport_excerpt')) return sampleSession(story, params, options);
    if (params.has('excerpt_nonce') || params.has('excerpt_origin')) throw invalid();
    const host = hostCredentials(params);
    // The v2 SDK has already read its launch credentials. A cross-site frame may
    // lack Web Storage, in which case the bootstrap passes both fields by fragment.
    const supplied = params.has('ayrport_origin') || params.has('ayrport_nonce');
    const continuing = params.has('ayrport_continue');
    if (supplied && (!host || params.size !== (continuing ? 3 : 2))) throw invalid();
    let routeId = null;
    if (continuing) {
      if ((!supplied && params.size !== 1) || (window.parent === window ? !local() : !host)) throw invalid();
      // The authorized launch supplies only a slug, never state or an arbitrary destination.
      routeId = findExcerpt(story, single(params, 'ayrport_continue')).routeId;
    }
    if (continuing || supplied) {
      window.history.replaceState(null, '', window.location.pathname + window.location.search);
    }
    return fullSession(story, routeId, options, host);
  }

  window.AyrportStories = Object.freeze({ version: '1.0.0', open, findExcerpt });
})(window);
