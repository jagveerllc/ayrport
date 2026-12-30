// SPDX-License-Identifier: Apache-2.0
// Ayrport Stories reader. All authored strings are text, never HTML.
(() => {
  'use strict';

  const root = document.getElementById('reader');
  const icons = {
    book: '<path d="M12 6c-2.8-2-6.4-2-10-1v14c3.6-1 7.2-1 10 1 2.8-2 6.4-2 10-1V5c-3.6-1-7.2-1-10 1v14"/>',
    pause: '<path stroke-width="2.8" d="M8 5v14m8-14v14"/>',
    play: '<path d="m7 4 12 8-12 8z" fill="currentColor"/>',
    right: '<path d="M3 12h18m-8-8 8 8-8 8"/>',
    left: '<path d="M21 12H3m8-8-8 8 8 8"/>',
    bookmark: '<path d="M5 4a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v17l-7-5-7 5z"/><path d="m9 9 2 2 4-4"/>',
    listen: '<path d="M3 16v-5a9 9 0 0 1 18 0v5M3 15q0-3 3-3h2v9H6q-3 0-3-3zm18 0q0-3-3-3h-2v9h2q3 0 3-3z"/>',
    wave: '<path d="M3 10v4m4-8v12m5-15v18m5-13v8m4-6v4"/>',
    replay: '<path d="M3 4v6h6M3 10a9 9 0 1 1 1 7"/>',
    close: '<path d="m5 5 14 14M19 5 5 19"/>',
    reveal: '<path d="M2 12s3.8-7 10-7 10 7 10 7-3.8 7-10 7S2 12 2 12Z"/><circle cx="12" cy="12" r="3"/>',
    star: '<path d="M12 0l1.8 9 5.7-4.5-4.5 5.7 9 1.8-9 1.8 4.5 5.7-5.7-4.5L12 24l-1.8-9-5.7 4.5L9 13.8 0 12l9-1.8-4.5-5.7L10.2 9Z" fill="currentColor" stroke="none"/>',
  };
  const icon = name => '<svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' + icons[name] + '</svg>';
  const get = id => root.querySelector('#' + id);

  function buildUI() {
    root.innerHTML = `
      <div id="art" role="img"></div>
      <div class="shade"></div>
      <div id="visual" hidden><div id="figure"></div></div>
      <header>
        <button id="contents" aria-haspopup="dialog">${icon('book')} <span id="counter"></span></button>
        <span id="save" role="status"></span>
        <button id="adopt" hidden>Keep this place</button>
        <button id="retry" hidden>Retry save</button>
        <button id="settings" class="round" aria-label="Reading settings" aria-haspopup="dialog" title="Reading settings">Aa</button>
        <button id="pause" class="round" aria-label="Pause" title="Pause">${icon('pause')}</button>
      </header>
      <div class="reading">
        <article tabindex="0" aria-labelledby="heading">
          <div class="eyebrow">${icon('star')}<span id="label"></span></div>
          <h1 id="heading"></h1>
          <div id="passage"></div>
          <div id="captions" hidden></div>
          <button id="inspect" aria-haspopup="dialog" hidden></button>
          <button id="reveal" hidden>${icon('reveal')} <span></span></button>
          <div id="discovery" aria-live="polite"></div>
          <div id="choices" role="group" aria-label="Your decision" hidden></div>
        </article>
      </div>
      <footer>
        <div class="progress" aria-hidden="true"></div>
        <nav aria-label="Reading">
          <button id="previous" class="round" aria-label="Previous scene" title="Previous scene">${icon('left')}</button>
          <button id="listen">${icon('listen')} Listen</button>
          <button id="next" class="primary"></button>
        </nav>
      </footer>
      <span id="announcement" class="visually-hidden" aria-live="polite"></span>
      <span id="notice" role="status" hidden></span>
      <dialog id="options" aria-labelledby="options-title">
        <h2 id="options-title">Reading settings</h2>
        <button class="close round" aria-label="Close settings">${icon('close')}</button>
        <div class="line"><span>Text size</span>
          <button id="smaller" aria-label="A− Smaller text">A−</button>
          <output id="size">100%</output>
          <button id="larger" aria-label="A+ Larger text">A+</button>
        </div>
        <label class="line">Auto-advance<input id="autoplay" type="checkbox" role="switch"></label>
        <label class="line">Reduce motion<input id="motion" type="checkbox" role="switch"></label>
        <label class="line">Solid text panel<input id="contrast" type="checkbox" role="switch"></label>
        <label class="line" id="caption-row">Sound captions<input id="caption-switch" type="checkbox" role="switch" checked></label>
        <label class="line" id="pace">Playback speed
          <select id="speed" aria-label="Playback speed">
            <option value="0.5">0.5×</option><option value="0.75">0.75×</option>
            <option selected value="1">1×</option>
            <option value="1.25">1.25×</option><option value="1.5">1.5×</option>
            <option value="1.75">1.75×</option><option value="2">2×</option>
          </select>
        </label>
        <p id="shortcuts">Use the left and right arrow keys to turn pages. Press Space to pause.</p>
      </dialog>
      <dialog id="chapters" aria-labelledby="chapter-title">
        <h2 id="chapter-title">Contents</h2>
        <button class="close round" aria-label="Close contents">${icon('close')}</button>
        <ol></ol>
      </dialog>
      <dialog id="inventory" aria-labelledby="inventory-title">
        <h2 id="inventory-title"></h2>
        <button class="close round" aria-label="Close objects">${icon('close')}</button>
        <div id="objects"></div>
        <p id="object-text" aria-live="polite"></p>
      </dialog>
      <dialog id="conflict" aria-labelledby="conflict-title">
        <h2 id="conflict-title">Two reading positions</h2>
        <p>Your bookmark changed while you were reading. Which place should we keep?</p>
        <button id="remote"></button><button id="local"></button>
      </dialog>`;
  }

  async function open(story) {
    document.documentElement.lang = story.language;
    document.title = story.title;
    root.dataset.readerVersion = AyrportStories.version;
    root.dataset.format = story.format || 'illustrated-story';
    const rtl = story.direction ? story.direction === 'rtl' : /^(ar|fa|he|ur)(-|$)/.test(story.language);
    root.dir = rtl ? 'rtl' : 'ltr';
    buildUI();

    const motion = matchMedia('(prefers-reduced-motion: reduce)');
    let bridge, art, audio, current, revealed, index;
    let elapsed = 0, voiceOffset = 0, lastTick = 0, lastSave = 0, speed = 1;
    let narrator = false, voicePlaying = false, voiceEnded = false, blocked = false;
    let generation = 0, fontScale = 100, complete = false, paused = false, disposed = false;
    let noticeTimer, timer, dialog, active = false;
    let hostPaused = false, scrollTimer, resizeObserver;
    let history = [], choiceIds = [], inspected = new Set();
    const abort = new AbortController();
    const listen = (node, type, handler) => node.addEventListener(type, handler, {signal:abort.signal});
    const click = (id, handler) => listen(get(id), 'click', handler);
    const allScenes = new Map(story.scenes.map(scene => [scene.id, scene]));
    const page = root.querySelector('article');

    bridge = await AyrportStories.open(story, {onCommand, onStatus});
    const preview = bridge.mode === 'excerpt';
    const scenes = preview ? bridge.excerpt.scenes.map(id => allScenes.get(id)) : story.scenes;
    const first = preview ? scenes[0].id : story.start;
    const branching = !preview && scenes.some(s => s.choices);
    root.dataset.branching = String(branching);
    get('caption-row').hidden = !scenes.some(s => s.captions);
    const narrationAvailable = !!globalThis.StoryAudio && scenes.some(scene => scene.audio);
    if (narrationAvailable) audio = StoryAudio.mount({onEnded, onError});
    get('motion').checked = motion.matches || bridge.reducedMotion;
    get('autoplay').checked = preview;
    root.dataset.mode = bridge.mode;
    root.querySelector('header').hidden = preview;
    narrator = preview && !bridge.muted;

    // Saving is controlled by the host. Never write on initial restore, preview,
    // or speculative entry into a reader with an existing protected bookmark.
    function snapshot() {
      const top = page.getBoundingClientRect().top;
      const anchor = Array.from(get('passage').children).find(p => p.getBoundingClientRect().bottom > top);
      return {
        sceneId: current.id, chapterId: current.chapterId || current.id,
        paragraphId: (anchor || get('passage').lastElementChild)?.dataset.anchor,
        history: history.slice(), choiceIds: choiceIds.slice(), inspected: Array.from(inspected),
        revealed, offsetSeconds: voiceTime(), completed: complete
      };
    }

    function save() {
      // After a failed write the bridge keeps the latest position queued for Retry.
      if (!current || preview || bridge.protected || bridge.state === 'conflict') return;
      lastSave = performance.now();
      bridge.save(snapshot());
    }

    function onStatus(status) {
      if (!bridge || disposed || bridge.mode === 'excerpt') return;
      const labels = {
        preview: 'Preview only', device: 'On this device', saved: 'Saved', saving: 'Saving…', unavailable: 'Session only',
        failed: 'Not saved', protected: 'Trying this scene', conflict: 'Two bookmarks'
      };
      const label = labels[status.state];
      const region = get('save');
      region.dataset.state = status.state;
      region.hidden = !label || (status.state === 'device' && !status.bookmark);
      region.innerHTML = (status.state === 'saved' || status.state === 'device' ? icon('bookmark') : '') + (label || '');
      get('adopt').hidden = status.state !== 'protected';
      get('retry').hidden = status.state !== 'failed';
      if (status.state === 'conflict') {
        const theirs = allScenes.get(status.remote?.sceneId);
        const stamp = time => time ? ' · ' + new Date(time).toLocaleString() : '';
        get('remote').textContent = theirs ? 'Resume saved · ' + theirs.title + stamp(status.remote.updatedAt) : 'Use saved place';
        get('local').textContent = 'Keep current · ' + current.title + stamp(status.local?.updatedAt);
        showDialog(get('conflict'));
      }
    }

    function restore(bookmark, route) {
      const valid = allScenes.has(bookmark?.sceneId);
      const target = preview ? first : (route || (valid ? bookmark.sceneId : first));
      if (bookmark && !valid && !route) message('This edition has changed. Turn the page to save a new place.');
      if (bridge.recovered) message('This chapter changed. Your earlier place stays saved until you choose Keep this place.');
      const saved = valid && !route && !preview ? bookmark : null;
      history = saved?.history?.slice() || [];
      choiceIds = saved?.choiceIds?.slice() || [];
      visit(target, saved, true);
    }

    function message(text) {
      const region = get('notice');
      region.textContent = text;
      region.hidden = false;
      clearTimeout(noticeTimer);
      noticeTimer = setTimeout(() => { region.hidden = true; }, 4000);
    }

    function moreText() {
      if (!current?.paragraphIds || preview || get('autoplay').checked || voicePlaying) return false;
      const body = (current.captions && !get('captions').hidden) ? get('captions') : get('passage');
      return body.getBoundingClientRect().bottom > page.getBoundingClientRect().bottom + 4;
    }

    function updatePageButton() {
      const next = get('next');
      const label = moreText() ? 'More' : complete ? 'Replay' :
        preview && index === scenes.length - 1 ? 'Finish' : !preview && current?.choices ? 'Choose' : 'Next';
      if (label === next.dataset.label) return;
      next.dataset.label = label;
      page.dataset.more = String(label === 'More');
      next.innerHTML = label + ' ' + icon(label === 'Replay' ? 'replay' : 'right');
    }

    function renderPassage() {
      root.dataset.scene = current.id;
      root.dataset.image = String(!!current.image);
      root.dataset.revealed = String(revealed);
      const opening = !preview && current.id === story.start;
      root.dataset.opening = String(opening);
      get('label').textContent = opening ? current.title : story.title;
      const heading = get('heading');
      heading.textContent = current.title;
      if (opening) {
        // A short trailing line set in italic echoes a printed title page.
        const words = story.title.trim().split(/\s+/);
        heading.textContent = story.title;
        if (words.length >= 4 && words.length <= 7) {
          const ending = document.createElement('em');
          ending.textContent = words.slice(-2).join(' ');
          heading.replaceChildren(words.slice(0,-2).join(' ') + ' ', ending);
        }
      }
      const variant = current.variants?.find(v => choiceIds.includes(v.whenChoiceId));
      const passage = variant?.text || current.text;
      get('passage').replaceChildren(...passage.map((line, i) => {
        const p = document.createElement('p');
        p.textContent = line;
        if (current.paragraphIds) p.dataset.anchor = current.paragraphIds[i];
        return p;
      }));
      updateCaptions();
      renderChoices();
      const revealButton = get('reveal');
      revealButton.hidden = !current.interaction || revealed;
      revealButton.querySelector('span').textContent = current.interaction?.label || '';
      get('discovery').textContent = revealed ? current.interaction.reveal : '';
      const counter = branching ? 'Path' : index + 1 + ' / ' + scenes.length;
      get('counter').textContent = counter;
      get('contents').setAttribute('aria-label', branching ? 'Path · ' + current.title : 'Contents, scene ' + counter);
      get('previous').hidden = preview || !(history.length || (!branching && index > 0));
      get('next').hidden = false;
      root.style.setProperty('--progress', (index+1) / scenes.length * 100 + '%');
      page.scrollTop = 0;
      updatePageButton();
      const path = branching ? new Set([...history, current.id, first]) : null;
      root.querySelectorAll('#chapters li button').forEach((item, i) => {
        item.parentElement.hidden = branching && !path.has(scenes[i].id);
        item.setAttribute('aria-current', i === index ? 'step' : 'false');
      });
      get('announcement').textContent = [current.title, ...passage, ...(current.captions && get('caption-switch').checked
        ? current.captions : []), ...(preview ? [] : current.choices?.map(o => o.label) || [])].join(' ');
      if (!motionReduced()) {
        page.animate([{opacity:0.25, transform:'translateY(5px)'}, {opacity:1, transform:'none'}], {duration:320});
      }
    }

    // The path records only decisions the reader made. Erase the old future
    // when travelling backwards, including conditional text and choice IDs.
    function rewind(id) {
      const i = history.indexOf(id);
      history = history.slice(0, Math.max(0, i));
      choiceIds = choiceIds.slice(0, history.filter(step => allScenes.get(step).choices).length);
      visit(id);
    }

    function updateCaptions() {
      const target = get('captions');
      target.hidden = !current?.captions || !get('caption-switch').checked;
      target.replaceChildren();
      for (const label of current?.captions || []) {
        if (target.childNodes.length) target.append(' · ');
        const span = document.createElement('span');
        span.textContent = label;
        // Keep the whole transcript readable, including in self-paced mode.
        const timing = /^\[(\d+(?:\.\d+)?)–(\d+(?:\.\d+)?) s\] /.exec(label);
        if (timing) {
          span.dataset.from = timing[1];
          span.dataset.until = timing[2];
        }
        target.append(span);
      }
    }

    function renderChoices() {
      const options = get('choices');
      options.hidden = preview || !current.choices || (current.interaction && !revealed);
      root.dataset.decision = String(!options.hidden);
      options.replaceChildren();
      if (options.hidden) return;
      for (const choice of current.choices) {
        const button = document.createElement('button');
        button.textContent = choice.label;
        button.onclick = () => {
          if (!active || dialog || !button.isConnected) return;
          history.push(current.id);
          choiceIds.push(choice.id);
          visit(choice.next);
          page.focus({ preventScroll: true });
        };
        options.append(button);
      }
    }

    function markObjects() {
      for (const button of root.querySelectorAll('[data-object]')) {
        const seen = inspected.has(button.dataset.object);
        button.dataset.seen = String(seen);
        const point = current.hotspots.find(item => item.id === button.dataset.object);
        const number = button.parentElement === get('figure') ? button.textContent + ' · ' : '';
        button.setAttribute('aria-label', number + point.label + (seen ? ' · inspected' : ''));
      }
      if (current.hotspots) get('inspect').textContent = 'Objects · ' + inspected.size + ' / ' + current.hotspots.length;
    }

    function inspect(id) {
      if (!current.hotspots || hostPaused || disposed || (dialog && dialog !== get('inventory'))) return;
      const point = current.hotspots.find(item => item.id === id);
      if (id && !point) return;
      const inventory = get('inventory');
      get('object-text').textContent = point?.text || '';
      if (point) inspected.add(point.id);
      for (const button of get('objects').children)
        button.setAttribute('aria-pressed', String(button.dataset.object === id));
      markObjects();
      showDialog(inventory);
      if (point) {
        save();
        get('object-text').scrollIntoView({block:'nearest'});
      }
    }

    // SVG images are decoded as images only. Creating a live document here
    // would allow arbitrary script and external subrequests in a scene.
    function renderIllustration() {
      const box = get('visual'), figure = get('figure'), objects = get('objects');
      resizeObserver?.disconnect();
      const oldImage = figure.querySelector('img');
      if (oldImage) {
        oldImage.onload = oldImage.onerror = null;
        oldImage.removeAttribute('src');
      }
      figure.replaceChildren();
      objects.replaceChildren();
      figure.removeAttribute('style');
      figure.dataset.motion = current.motion || 'none';
      get('inspect').hidden = !current.hotspots;
      box.hidden = !current.image && !current.hotspots;
      if (box.hidden) return;
      if (current.image) {
        const image = new Image();
        image.alt = '';
        image.decoding = 'async';
        const fit = () => {
          if (!image.naturalWidth || !image.naturalHeight) return;
          const scale = Math.min(box.clientWidth / image.naturalWidth, box.clientHeight / image.naturalHeight);
          figure.style.width = image.naturalWidth * scale + 'px';
          figure.style.height = image.naturalHeight * scale + 'px';
        };
        image.onload = fit;
        image.onerror = () => message(current.description);
        resizeObserver = new ResizeObserver(fit);
        resizeObserver.observe(box);
        figure.append(image);
        image.src = current.image;
      }
      get('inventory-title').textContent = current.title + ' · Objects';
      for (const [i, point] of (current.hotspots || []).entries()) {
        const button = document.createElement('button');
        button.textContent = point.label;
        button.dataset.object = point.id;
        button.onclick = () => inspect(point.id);
        objects.append(button);
        if (point.x === undefined) continue;
        const marker = document.createElement('button');
        marker.textContent = String(i + 1);
        marker.dataset.object = point.id;
        marker.title = point.label;
        marker.setAttribute('aria-haspopup', 'dialog');
        marker.style.left = 'clamp(0px,' + point.x + '% - 22px,100% - 44px)';
        marker.style.top = 'clamp(0px,' + point.y + '% - 22px,100% - 44px)';
        marker.onclick = () => inspect(point.id);
        figure.append(marker);
      }
      markObjects();
    }

    // Track narration and timed silent playback without moving the reader's
    // scroll position between cues. A manual page turn remains available.
    function followParagraph(seconds) {
      const cues = current.paragraphCueSeconds;
      if (!cues) return;
      let at = cues.length - 1;
      while (at > 0 && seconds < cues[at]) --at;
      const paragraphs = Array.from(get('passage').children);
      const highlighted = paragraphs[at];
      if (highlighted.hasAttribute('aria-current')) return;
      for (const p of paragraphs) p.removeAttribute('aria-current');
      highlighted.setAttribute('aria-current', 'true');
      const rect = highlighted.getBoundingClientRect();
      const bounds = page.getBoundingClientRect();
      if (rect.top < bounds.top || rect.bottom > bounds.bottom) {
        page.scrollBy({ top: rect.top - bounds.top - 10, behavior: motionReduced() ? 'instant' : 'smooth' });
      }
    }

    function visit(id, bookmark = null, restoring = false) {
      const destination = scenes.findIndex(s => s.id === id);
      if (destination < 0) throw new Error('Unknown scene');
      stopVoice();
      clearTimeout(scrollTimer);
      voiceEnded = blocked = false;
      index = destination;
      current = scenes[index];
      const interaction = current.interaction;
      const seconds = bookmark?.offsetSeconds;
      voiceOffset = Number.isFinite(seconds) && seconds > 0 && seconds < current.durationSeconds ? seconds : 0;
      elapsed = voiceOffset;
      lastTick = performance.now();
      complete = !preview && !current.next && !current.choices;
      inspected = new Set(bookmark?.inspected || []);
      revealed = !!interaction && (bookmark?.revealed === true || voiceOffset >= interaction.atSeconds);
      renderPassage();
      art?.destroy();
      const canvas = get('art');
      canvas.replaceChildren();
      canvas.setAttribute('aria-label', current.description);
      renderIllustration();
      art = globalThis.StoryArt?.mount(canvas, current, {
        onReveal:reveal, onInspect:inspect, reducedMotion:motionReduced(), revealed, paused:!active
      });
      if (bookmark?.paragraphId) {
        const anchor = Array.from(get('passage').children).find(p => p.dataset.anchor === bookmark.paragraphId);
        if (anchor && anchor !== get('passage').firstChild) {
          page.scrollTop = anchor.getBoundingClientRect().top - page.getBoundingClientRect().top;
        }
      }
      if (!restoring) save();
      playVoice();
    }

    function reveal() {
      if (revealed || !current.interaction || !active) return;
      revealed = true;
      root.dataset.revealed = 'true';
      if (document.activeElement === get('reveal')) get('next').focus({preventScroll:true});
      get('reveal').hidden = true;
      get('discovery').textContent = current.interaction.reveal;
      renderChoices();
      // Keep a large-text reader's new line in view without moving the viewport.
      page.scrollTop = page.scrollHeight;
      art?.reveal();
      updateClock();
      save();
    }

    function advance(manual) {
      if (!active || (preview && complete)) return;
      if (manual && moreText()) {
        const line = parseFloat(getComputedStyle(page).lineHeight);
        const space = Math.max(1, page.clientHeight - 12);
        const shift = line > space ? space : Math.max(1, Math.floor(space / line) - 1) * line;
        page.scrollBy({ top: shift, behavior: 'instant' });
        updatePageButton();
        return;
      }
      if (current.interaction && !revealed) {
        reveal();
        return;
      }
      if (!preview && current.choices) {
        if (manual) {
          const choices = get('choices');
          page.scrollTop = choices.offsetTop - page.offsetTop;
          choices.querySelector('button')?.focus({ preventScroll: true });
        }
        return;
      }
      const next = preview ? scenes[index + 1]?.id : current.next;
      if (next) {
        if (branching) history.push(current.id);
        visit(next);
      }
      else if (preview) {
        complete = true;
        get('next').hidden = true;
        updatePlayback();
        bridge.finished();
      } else if (manual) rewind(first);
      else {
        get('autoplay').checked = false;
        updateClock();
        save();
      }
    }

    function voiceTime() {
      return voicePlaying ? audio.getTime() : voiceOffset;
    }

    function renderVoice() {
      const button = get('listen');
      button.hidden = !audio || !current.audio || (preview && !blocked);
      const enabled = narrator && !voiceEnded;
      const label = enabled ? 'Voice on' : blocked ? 'Play voice' : voiceEnded ? 'Listen again' : 'Listen';
      button.setAttribute('aria-pressed', String(enabled));
      button.setAttribute('aria-label', label);
      button.title = enabled ? 'Turn off narration' : label;
      button.innerHTML = icon(enabled ? 'wave' : 'listen') + ' ' + label;
    }

    function onEnded() {
      if (!voicePlaying || !active) return;
      voicePlaying = false;
      voiceEnded = true;
      voiceOffset = 0;
      renderVoice();
      updateClock();
      if (!preview && get('autoplay').checked) advance(false);
      else save();
    }

    function onError() {
      voicePlaying = narrator = false;
      blocked = true;
      updateClock();
      renderVoice();
      message('Tap Play voice to try again. You can keep reading silently.');
    }

    function stopVoice() {
      generation++;
      voicePlaying = false;
      audio?.stop();
    }

    function playVoice() {
      renderVoice();
      if (!active || !narrator || !current.audio || !audio || voicePlaying || voiceEnded) return updateClock();
      const token = ++generation;
      voicePlaying = true;
      updateClock();
      Promise.resolve(audio.play(current, voiceOffset, speed)).catch(() => {
        if (generation === token && voicePlaying) onError();
      });
    }

    function pauseVoice() {
      if (!voicePlaying) return;
      voiceOffset = voiceTime();
      voicePlaying = false;
      generation++;
      audio.pause();
      updateClock();
    }

    function setSpeed(rate) {
      if (preview || rate === speed) return;
      // Some hooks use a scheduled Web Audio timeline at 1× and pitch-preserving
      // media at other speeds. Resume those at the same source time, without
      // visiting the scene again or starting a paused reader.
      if (timer) updateElapsed(performance.now());
      const switchClock = voicePlaying && (speed === 1 || rate === 1);
      if (switchClock) pauseVoice();
      speed = rate;
      get('speed').value = String(rate);
      if (switchClock) playVoice();
      else audio?.setRate(rate);
    }

    // Silent, self-paced reading never needs a polling loop.
    function updateClock() {
      const decision = !preview && current?.choices && (!current.interaction || revealed);
      updatePageButton();
      const needed = active && (voicePlaying || (get('autoplay').checked && !decision));
      if (needed && !timer) {
        lastTick = performance.now();
        timer = setInterval(tick, 100);
      } else if (!needed && timer) {
        clearInterval(timer);
        timer = null;
      }
    }

    function updateElapsed(now) {
      // Audio already reports media time at the selected speed. Only the
      // silent clock needs scaling. Excerpts retain their exact host duration.
      if (voicePlaying && !preview) elapsed = voiceTime();
      else elapsed += (now - lastTick) * speed / 1000;
      lastTick = now;
    }

    function tick() {
      const now = performance.now();
      updateElapsed(now);
      const timed = get('autoplay').checked;
      const pos = preview && voicePlaying ? voiceTime() : voicePlaying || timed ? elapsed : 0;
      followParagraph(pos);
      for (const sound of get('captions').children) {
        if (pos >= Number(sound.dataset.from) && pos < Number(sound.dataset.until))
          sound.setAttribute('aria-current', 'time');
        else sound.removeAttribute('aria-current');
      }
      if (current.interaction && !revealed && pos >= current.interaction.atSeconds) reveal();
      if (voicePlaying && !preview && now - lastSave >= 5000) save();
      if (timed && (preview || !voicePlaying) && elapsed >= current.durationSeconds) advance(false);
    }

    function updatePlayback() {
      const running = !disposed && !paused && !hostPaused && !dialog && !document.hidden && !(preview && complete);
      root.dataset.paused = String(!running);
      root.inert = hostPaused || disposed;
      get('pause').innerHTML = paused ? icon('play') + ' <span>Resume</span>' : icon('pause');
      get('pause').title = paused ? 'Resume' : 'Pause';
      get('pause').setAttribute('aria-label', get('pause').title);
      if (active === running) return;
      active = running;
      art?.setPaused(!running);
      updateClock();
      if (active) {
        if (current) playVoice();
      } else {
        pauseVoice();
        save();
      }
    }

    function motionReduced() {
      return get('motion').checked || (preview && bridge.reducedMotion);
    }

    function updateMotion() {
      root.dataset.reducedMotion = String(motionReduced());
      art?.setReducedMotion(motionReduced());
    }

    function onCommand(command) {
      if (!bridge || disposed) return;
      if (command.type === 'dispose') return dispose();
      if (!preview) {
        if (command.type === 'speed') {
          get('pace').hidden = true;
          setSpeed(command.rate);
        } else if (command.type === 'pause' || command.type === 'resume') {
          hostPaused = command.type === 'pause';
          updatePlayback();
        } else if (command.type === 'listen' && audio && !narrator) {
          get('listen').click();
        } else if (command.type === 'restart' && !dialog && !['conflict', 'saving', 'failed'].includes(bridge.state)) {
          bridge.protect();
          rewind(first);
        }
        return;
      }
      if (command.type === 'restart') {
        complete = false;
        paused = command.paused;
        narrator = !command.muted;
        visit(first);
        updatePlayback();
      } else if (command.type === 'mute') {
        narrator = !command.muted;
        if (!narrator) {
          blocked = false;
          pauseVoice();
          renderVoice();
        } else {
          voiceOffset = elapsed;
          playVoice();
        }
      } else {
        paused = command.paused;
        updatePlayback();
      }
    }

    function dispose() {
      if (disposed) return;
      disposed = true;
      updatePlayback();
      clearTimeout(noticeTimer);
      clearTimeout(scrollTimer);
      panelObserver.disconnect();
      resizeObserver?.disconnect();
      abort.abort();
      art?.destroy();
      audio?.destroy();
      bridge.dispose?.();
    }

    function showDialog(target) {
      if (dialog === target) return;
      dialog?.close();
      dialog = target;
      updatePlayback();
      dialog.showModal();
    }

    function resize(value) {
      fontScale = value;
      root.style.setProperty('--scale', String(value / 100));
      get('size').textContent = value + '%';
      get('smaller').disabled = value <= 85;
      get('larger').disabled = value >= 200;
    }

    function navigate(step) {
      if (paused && !preview) {
        paused = false;
        updatePlayback();
      }
      if (!active) return;
      if (step > 0) advance(true);
      else if (branching && history.length) rewind(history.at(-1));
      else if (!branching && index > 0) visit(scenes[index - 1].id);
    }

    const chapters = get('chapters').querySelector('ol');
    for (const [i, scene] of scenes.entries()) {
      const li = document.createElement('li');
      const button = document.createElement('button');
      button.textContent = (branching ? '' : (i + 1) + '. ') + scene.title;
      listen(button, 'click', () => {
        get('chapters').close();
        if (scene.id !== current.id) rewind(scene.id);
      });
      li.append(button);
      chapters.append(li);
    }
    for (const modal of root.querySelectorAll('dialog')) {
      listen(modal, 'close', () => {
        if (dialog === modal) {
          dialog = null;
          updatePlayback();
        }
      });
      const close = modal.querySelector('.close');
      if (close) listen(close, 'click', () => modal.close());
      else listen(modal, 'cancel', e => e.preventDefault());
    }

    click('settings', () => showDialog(get('options')));
    click('inspect', () => inspect());
    listen(get('contrast'), 'change', () => { root.dataset.contrast = String(get('contrast').checked); });
    listen(get('caption-switch'), 'change', updateCaptions);
    const panelObserver = new ResizeObserver(updatePageButton);
    panelObserver.observe(page);
    panelObserver.observe(get('passage'));
    listen(page, 'scroll', () => {
      updatePageButton();
      clearTimeout(scrollTimer);
      if (active && current?.paragraphIds && !preview) scrollTimer = setTimeout(save, 600);
    });
    click('contents', () => showDialog(get('chapters')));
    click('larger', () => resize(Math.min(200, fontScale + 15)));
    click('smaller', () => resize(Math.max(85, fontScale - 15)));
    click('next', () => navigate(1));
    click('previous', () => navigate(-1));
    click('pause', () => { paused = !paused; updatePlayback(); });
    click('reveal', () => { if (paused && !preview) navigate(1); else reveal(); });
    click('adopt', () => bridge.adopt(snapshot()));
    click('retry', () => bridge.retry());
    for (const choice of ['local', 'remote']) {
      click(choice, async () => {
        const bookmark = await bridge.resolveConflict(choice);
        if (bridge.state === 'conflict') return;
        if (choice === 'remote' && bridge.state !== 'failed') restore(bookmark);
        get('conflict').close();
      });
    }
    click('listen', () => {
      if (narrator && !voiceEnded) {
        narrator = false;
        pauseVoice();
        save();
      } else {
        narrator = true;
        blocked = voiceEnded = false;
        paused = false;
        updatePlayback();
        playVoice();
      }
      renderVoice();
    });
    listen(get('autoplay'), 'change', () => { elapsed = voiceOffset; updateClock(); });
    listen(get('speed'), 'change', () => setSpeed(Number(get('speed').value)));
    listen(get('motion'), 'change', updateMotion);
    listen(motion, 'change', () => { get('motion').checked = motion.matches; updateMotion(); });
    listen(document, 'keydown', e => {
      if (dialog || preview || e.ctrlKey || e.altKey || e.metaKey) return;
      if (e.key === 'ArrowRight' || e.key === 'ArrowLeft') {
        e.preventDefault();
        navigate((e.key === 'ArrowRight') !== rtl ? 1 : -1);
      } else if (e.code === 'Space' && !e.target.closest('button')) {
        e.preventDefault();
        if (!e.repeat) get('pause').click();
      }
    });
    listen(document, 'visibilitychange', updatePlayback);
    listen(window, 'pagehide', e => { if (!e.persisted) dispose(); });

    resize(100);
    updateMotion();
    paused = !!bridge.paused;
    restore(bridge.bookmark, bridge.routeId);
    onStatus({state:bridge.state, bookmark:bridge.bookmark});
    bridge.ready({playbackSpeed: true});
    updatePlayback();
    bridge.started();
  }

  const storyData = document.getElementById('story-data');
  open(JSON.parse(storyData.textContent)).catch(() => {
    root.setAttribute('role', 'alert');
    root.textContent = 'This story could not open. Please reload or try opening the book again.';
  });
})();
