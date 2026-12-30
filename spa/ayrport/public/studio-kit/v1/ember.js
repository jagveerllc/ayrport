/**
 * Ayrport game SDK · Ember Pass v1
 * Copyright (C) 2026 The Ayrport Authors
 * SPDX-License-Identifier: Apache-2.0
 */
(() => {
  'use strict';
  // ART START
  const skies = [
    ['#392655', '#cd5264', '#ffad61', '#ffedaf', '#e98265', '#bd5760', '#763c61'],
    ['#23376d', '#4796a5', '#ffdc96', '#fff6d1', '#d88264', '#85526a', '#453c62'],
    ['#16092f', '#493a8c', '#fa6474', '#ffd899', '#c34364', '#713067', '#342553'],
  ];
  const sandstone = [
    ['#682d46', '#a54042', '#803446', '#ac4541', '#c85a42'],
    ['#a43840', '#cc4d36', '#b33d35', '#d55b39', '#ed7744'],
  ];
  const cactus = [
    [-0.14, 0], [-0.14, 0.8], [-0.59, 0.94], [-0.59, 1.6], [-0.43, 1.6],
    [-0.4, 1.1], [-0.14, 1.07], [-0.14, 2.3], [0.14, 2.3], [0.14, 1.43],
    [0.39, 1.52], [0.39, 1.94], [0.57, 1.94], [0.57, 1.34], [0.14, 1.18], [0.14, 0],
  ];
  // ART END
  // VALIDATION START
  const bindings = {
    left: 'ArrowLeft',
    right: 'ArrowRight',
    brake: 'Space',
    restart: 'KeyR',
  };
  const art = 'a60ad941c11e3282b0082b41eb44ddf4ffc9f47683eef4c164c8cac1f338de88';

  const integer = (n, min, max) =>
    typeof n === 'number' && Number.isInteger(n) && min <= n && n <= max;
  const key = (id) => typeof id === 'string' && /^[a-z][a-z0-9-]{0,31}$/.test(id);
  const record = (o, fields) =>
    !!o &&
    typeof o === 'object' &&
    !Array.isArray(o) &&
    Object.keys(o).length === fields.split(' ').length &&
    fields.split(' ').every((k) => Object.hasOwn(o, k));
  const line = (s, max) =>
    typeof s === 'string' && s.length <= max && !/[\p{Cc}\p{Zl}\p{Zp}]/u.test(s);

  function list(items, min, max, check) {
    return (
      Array.isArray(items) &&
      integer(items.length, min, max) &&
      Array.from(items).every((i) => key(i?.id) && check(i)) &&
      new Set(items.map((i) => i.id)).size === items.length
    );
  }
  function course(l) {
    const f = l.fork;
    return (
      record(
        l,
        'id name hint grip acceleration camera assist controls points markers fork clean gold'
      ) &&
      line(l.name, 40) &&
      line(l.hint, 140) &&
      (l.camera === 'steady' || l.camera === 'chase') &&
      (l.controls === 'buttons' || l.controls === 'one-thumb') &&
      typeof l.assist === 'boolean' &&
      typeof l.clean === 'boolean' &&
      [l.grip, l.acceleration, l.gold].every(Number.isSafeInteger) &&
      (f === null ||
        (record(f, 'start end rise') && [f.start, f.end, f.rise].every(Number.isSafeInteger))) &&
      list(
        l.points,
        2,
        32,
        (p) => record(p, 'id z x y') && [p.x, p.y, p.z].every(Number.isSafeInteger)
      ) &&
      list(
        l.markers,
        0,
        48,
        (m) =>
          record(m, 'id kind z x width swing period') &&
          ['gate', 'checkpoint', 'pickup', 'hazard'].includes(m.kind) &&
          [m.z, m.x, m.width, m.swing, m.period].every(Number.isSafeInteger)
      )
    );
  }

  /** Permit unfinished settings and references in drafts, within a closed and bounded shape. */
  function isProject(data) {
    const p = data;
    return (
      record(p, 'format kit simulation seed progression assets bindings levels challenge') &&
      p.format === 'game/project.v1' &&
      p.kit === 'ember-v1' &&
      p.simulation === 1 &&
      p.progression === 'course.v1' &&
      Number.isSafeInteger(p.seed) &&
      record(p.assets, 'art') &&
      p.assets.art === art &&
      record(p.bindings, 'left right brake restart') &&
      Object.entries(bindings).every(([k, v]) => p.bindings[k] === v) &&
      record(p.challenge, 'level objective seconds slug') &&
      line(p.challenge.slug, 64) &&
      line(p.challenge.objective, 200) &&
      Number.isSafeInteger(p.challenge.seconds) &&
      (p.challenge.level === '' || key(p.challenge.level)) &&
      list(p.levels, 1, 8, course)
    );
  }

  // Glider motion in 600ths of a metre per tick. Braking buys at most five
  // steering ticks per metre. Starts and checkpoint retries have no lateral speed.
  const turnLimit = 72;
  const turnAcceleration = (grip) => 6 + 3 * grip;

  function reachFromRest(metres, grip) {
    const ticks = 5 * Math.max(0, metres);
    const acceleration = turnAcceleration(grip);
    const ramp = Math.min(ticks, Math.floor(turnLimit / acceleration));
    return (acceleration * ramp * (ramp + 1)) / 2 + (ticks - ramp) * turnLimit;
  }

  // Cubic Hermite spans with level tangents at the control points.
  function smooth(value) {
    const t = Math.max(0, Math.min(value, 1));
    return t * t * (3 - 2 * t);
  }
  function sample(course, z) {
    const points = course.points;
    let i = 1;
    while (i < points.length - 1 && points[i].z < z) i++;
    const a = points[i - 1],
      b = points[i];
    const t = smooth((z - a.z) / Math.max(1, b.z - a.z));
    const f = course.fork;
    const branch = f
      ? smooth((Math.min(z - f.start, f.end - z) * 4) / Math.max(1, f.end - f.start))
      : 0;
    return {
      x: a.x + (b.x - a.x) * t,
      y: a.y + (b.y - a.y) * t,
      z,
      split: branch * 4,
      rise: f ? f.rise * branch : 0,
    };
  }

  // Follow the reachable lateral interval from the start and every possible checkpoint.
  // Coordinates here use the simulation's 600 units per metre. The split locks the side
  // until the paths rejoin. A single tick of travel is allowed at the merge boundary.
  function unreachable(l) {
    if (!integer(l.grip, 1, 10)) return [];
    const missed = new Set();
    const fork = l.fork;
    const limit = turnLimit * 5;
    for (const start of [{ x: 0, z: 0 }, ...l.markers.filter((m) => m.kind === 'checkpoint')]) {
      let z = start.z;
      let left = 60 * start.x;
      let right = left;
      for (const gate of l.markers) {
        if (gate.kind !== 'gate' || gate.z <= z) continue;
        const reach = z === start.z ? reachFromRest(gate.z - z, l.grip) : limit * (gate.z - z);
        let low = left - reach,
          high = right + reach;
        if (fork && z < fork.end && gate.z > fork.end) {
          const before = limit * Math.max(0, fork.start - z);
          const after = limit * (gate.z - fork.end) + turnLimit;
          if (left > before) low = Math.max(low, -after);
          if (right < -before) high = Math.min(high, after);
        }
        left = Math.max(low, 60 * gate.x - 30 * gate.width);
        right = Math.min(high, 60 * gate.x + 30 * gate.width);
        if (left > right) {
          missed.add(gate);
          break;
        }
        z = gate.z;
      }
    }
    return [...missed];
  }

  function problems(data) {
    if (!isProject(data))
      return ['Open an Ember v1 project with supported controls and course objects.'];
    const errors = [];
    if (!integer(data.seed, 0, 4294967295))
      errors.push('Choose an integer seed from 0 to 4294967295.');
    const c = data.challenge;
    if (!data.levels.some((l) => l.id === c.level))
      errors.push('Choose an existing course for the challenge.');
    if (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(c.slug))
      errors.push('Use lowercase letters, numbers and single hyphens in the slug.');
    if (!c.objective.trim()) errors.push('Write the challenge objective.');
    if (!integer(c.seconds, 5, 120)) errors.push('Set a challenge time of 5 to 120 seconds.');
    for (const l of data.levels) {
      const issue = (message) => errors.push((l.name || l.id) + ' · ' + message);
      if (!l.name.trim()) issue('Name this course.');
      if (!integer(l.grip, 1, 10) || !integer(l.acceleration, 1, 10))
        issue('Set grip and acceleration from 1 to 10.');
      if (!integer(l.gold, 5, 120)) issue('Set a gold medal time of 5 to 120 seconds.');
      const finish = l.points.at(-1).z;
      if (l.points[0].z !== 0 || !integer(finish, 80, 1000))
        issue('Start at 0 m and finish at 80–1000 m.');
      l.points.forEach((p, i) => {
        const prev = l.points[i - 1];
        if (!integer(p.x, -24, 24) || !integer(p.y, -200, 0))
          issue('Set ' + p.id + ' within ±24 m and elevation −200 to 0 m.');
        if (!prev) return;
        const gap = p.z - prev.z;
        if (gap < 20 || 2 * Math.abs(p.x - prev.x) > gap || 3 * Math.abs(p.y - prev.y) > gap)
          issue(
            'Allow 20 m, twice the bend and three times the elevation change before ' + p.id + '.'
          );
      });
      const f = l.fork;
      if (
        f &&
        (f.start < 20 || f.end > finish - 20 || f.end - f.start < 40 || !integer(f.rise, 1, 8))
      )
        issue('Unreachable fork. Leave 20 m at each end, 40 m between branches and 1–8 m rise.');
      if (!l.markers.some((m) => m.kind === 'gate')) issue('Place at least one gate.');
      let z = 0;
      for (const m of l.markers) {
        if (m.z - z < 5 || m.z > finish - 5)
          issue('Leave 5 m between ' + m.id + ' and its neighbours, start and finish.');
        z = m.z;
        if (
          !integer(m.width, 8, m.kind === 'hazard' ? 40 : 80) ||
          m.swing < 0 ||
          2 * (Math.abs(m.x) + m.swing) + m.width > 80
        )
          issue('Resize or move ' + m.id + ' to fit inside the track.');
        if (!integer(m.period, 60, 360) || (m.kind !== 'hazard' && m.swing !== 0))
          issue('Only hazards may swing. Set ' + m.id + ' to a period of 60–360 ticks.');
        if (
          f &&
          z >= f.start &&
          z <= f.end &&
          (m.kind === 'gate' || Math.abs(m.x) * 2 < m.width + 2 * m.swing)
        )
          issue(
            'Unreachable fork object ' +
              m.id +
              '. Keep gates outside and other objects on one side.'
          );
      }
      for (const gate of unreachable(l))
        issue('Unreachable gate ' + gate.id + '. Widen it or allow more distance to steer.');
    }
    return errors;
  }

  // VALIDATION END
  const valid = (p) => problems(p).length === 0;
  const clamp = (x, lo, hi) => Math.max(lo, Math.min(x, hi));
  const approach = (value, target, delta) => value + clamp(target - value, -delta, delta);
  // 600 units/metre. Triangle-wave sweep with period in 60 Hz ticks.
  function position(marker, frame) {
    const phase = Math.abs(2 * (frame % marker.period) - marker.period);
    return (
      marker.x * 60 + Math.trunc((60 * marker.swing * (2 * phase - marker.period)) / marker.period)
    );
  }
  // The derivative of the renderer's smoothstep span is 6u(1-u).
  // Quantise u to 256ths and slopes to integer percentages, independent of
  // tessellation and frame rate. A branch rises over its first quarter and
  // descends over the last, so its ramp has four times the slope.
  function terrain(l, z, route) {
    let i = 1;
    while (l.points[i].z * 600 < z) i++;
    const a = l.points[i - 1],
      b = l.points[i];
    function gradient(distance, length) {
      const u = Math.trunc((256 * distance) / (600 * length));
      return (delta) => Math.trunc((600 * delta * u * (256 - u)) / (65536 * length));
    }
    const grade = gradient(z - a.z * 600, b.z - a.z);
    let bend = grade(b.x - a.x),
      slope = grade(b.y - a.y);
    const f = l.fork;
    if (route && f) {
      const entry = z - f.start * 600,
        exit = f.end * 600 - z;
      const ramp = 4 * Math.min(entry, exit);
      const span = f.end - f.start;
      if (ramp < span * 600) {
        const branch = gradient(ramp, span);
        const sign = entry < exit ? 1 : -1;
        bend += branch(16 * route * sign);
        if (route < 0) slope += branch(4 * f.rise * sign);
      }
    }
    return { bend, slope };
  }

  // A save stores only a stable course/flag ID. Recompute the fork and all spatial
  // state from the current project. A removed flag sends the player to the start.
  function simulation(project, options = {}) {
    if (!valid(project)) throw Error('Check the courses in this Ember v1 project.');
    const timed = options.challenge === true;
    const saved =
      !timed && !options.level && !options.spawn && options.progress?.schema === project.progression
        ? options.progress
        : null;
    const id = timed ? project.challenge.level : options.level;
    const index = (id) => project.levels.findIndex((l) => l.id === id);
    const first = id === undefined ? Math.max(0, index(saved?.level)) : index(id);
    if (first < 0) throw Error('Choose an existing course.');
    const s = {
      timed,
      tick: 0,
      status: 'playing',
      score: 0,
      remaining: timed ? project.challenge.seconds * 60 : 0,
      deaths: 0,
      medals: [],
      notice: '',
      until: 0,
    };
    let next, flagScore, partial;
    function announce(text, effect) {
      s.notice = text;
      s.until = s.tick + 66;
      if (effect) options.effect?.(effect);
    }
    function save() {
      if (!timed && !options.spawn)
        options.onSave?.({
          schema: project.progression,
          level: s.course.id,
          checkpoint: s.checkpoint?.id ?? null,
        });
    }
    function reset(flag) {
      s.checkpoint = flag;
      s.x = flag ? flag.x * 60 : 0;
      s.z = flag ? flag.z * 600 : 0;
      s.vx = 0;
      s.speed = 120;
      s.score = flagScore;
      const f = s.course.fork;
      s.route = f && s.z >= f.start * 600 && s.z < f.end * 600 ? (s.x < 0 ? -1 : 1) : 0;
      next = 0;
      while (s.course.markers[next]?.z * 600 <= s.z) next++;
      s.gates = s.course.markers.slice(0, next).filter((m) => m.kind === 'gate').length;
    }
    function enter(level, flag) {
      s.level = level;
      s.course = project.levels[level];
      s.finish = s.course.points.at(-1).z * 600;
      s.frame = s.deaths = 0;
      s.gateCount = s.course.markers.filter((m) => m.kind === 'gate').length;
      partial = !!flag;
      flagScore = s.score;
      reset(flag);
    }
    const course = project.levels[first];
    const checkpoint =
      saved?.level === course.id &&
      course.markers.find((m) => m.kind === 'checkpoint' && m.id === saved.checkpoint);
    enter(first, checkpoint || null);
    if (!timed && options.spawn !== undefined) {
      const gate = course.markers.find(
        (m) => m.kind === 'gate' && m.z === options.spawn?.y && m.x === options.spawn?.x
      );
      if (!gate) throw Error('Choose a gate on this course.');
      partial = true;
      reset(gate);
    }
    function finish(won, reason) {
      s.status = won ? 'won' : 'lost';
      announce(reason, s.status);
      options.onFinish?.({ won, score: s.score });
    }
    function collision(reason) {
      if (++s.deaths >= 3 || s.course.clean) return finish(false, reason);
      reset(s.checkpoint);
      announce(reason + ' · Retry ' + (s.checkpoint ? 'flag' : 'start'), 'fall');
    }
    function cross(m) {
      const hit = 2 * Math.abs(s.x - position(m, s.frame)) <= 60 * m.width;
      if (m.kind === 'gate') {
        if (!hit) return collision('Missed gate');
        s.gates++;
        s.score += 100;
        announce('Gate ' + s.gates + ' / ' + s.gateCount, 'gate');
      } else if (hit && m.kind === 'checkpoint') {
        s.checkpoint = m;
        flagScore = s.score;
        announce('Checkpoint', 'flag');
        save();
      } else if (hit && m.kind === 'hazard') collision('Barrier hit');
      else if (hit && m.kind === 'pickup') {
        s.score += 250;
        announce('◆ +250', 'light');
      }
    }
    function move(input) {
      const l = s.course,
        f = l.fork;
      // Keyboard and button bits share a turn rate with absolute thumb targets.
      const dir = Number(!!(input & 2)) - Number(!!(input & 1));
      let target = input & 8 ? clamp((input >> 4) - 40, -40, 40) * 60 : null;
      const m = l.markers[next];
      if (
        l.assist &&
        m?.kind === 'gate' &&
        m.z * 600 - s.z < 18000 &&
        Math.abs((target ?? s.x) - m.x * 60) <= m.width * 30 &&
        !dir
      )
        target = m.x * 60;
      const { bend, slope } = terrain(l, s.z, s.route);
      // On loose ground a coasting glider drifts to the outside of a bend.
      // An explicit steering command always has the full turn rate available.
      const drift = l.assist ? 0 : Math.trunc((-bend * (11 - l.grip)) / 100);
      const dx =
        target === null ? dir * turnLimit || drift : clamp(target - s.x, -turnLimit, turnLimit);
      s.vx = approach(s.vx, dx, turnAcceleration(l.grip));
      if (target !== null && Math.abs(target - s.x) <= Math.abs(s.vx)) s.vx = target - s.x;
      s.x = clamp(s.x + s.vx, -2400, 2400);
      // Descent increases speed while sharp bends and climbs take it away.
      const drag = Math.trunc(Math.abs(bend) / 3) + Math.trunc(slope / 2);
      const cap = clamp((s.route === -1 ? 320 : 230) - drag, 120, 360);
      s.speed = approach(s.speed, input & 4 ? 120 : cap, input & 4 ? 8 : l.acceleration);
      s.z = Math.min(s.finish, s.z + s.speed);
      if (f && s.z >= 600 * f.start && s.z < 600 * f.end) {
        if (!s.route) {
          s.route = s.x < 0 ? -1 : 1;
          announce(s.route < 0 ? 'High route · Boost' : 'Low route');
        }
        s.x = s.route * Math.max(30, s.x * s.route);
      } else s.route = 0;
    }
    function step(input = 0) {
      if (s.status !== 'playing') return;
      s.tick++;
      s.frame++;
      if (timed) s.remaining--;
      move(input);
      const m = s.course.markers[next];
      if (m && m.z * 600 <= s.z) {
        next++;
        cross(m);
      }
      if (s.status !== 'playing') return;
      if (s.z === s.finish) {
        const gold = s.frame <= s.course.gold * 60 && !s.deaths && !partial;
        s.medals.push(gold ? 'Gold' : 'Silver');
        s.score += gold ? 1000 : 500;
        if (timed || s.level === project.levels.length - 1)
          return finish(true, s.medals.join(' · '));
        enter(s.level + 1, null);
        announce(s.medals.at(-1) + ' · ' + s.course.name, 'flag');
        save();
      }
      if (timed && s.remaining === 0) finish(false, 'Time’s up');
    }
    return { state: s, step };
  }
  if (typeof module === 'object' && module.exports)
    module.exports = { valid, simulation, position };

  // Camera-space triangles share a single dynamic buffer. Keep the HUD on the
  // host canvas, so device loss can switch to software without losing a frame.
  function graphics(ctx, low, signal) {
    const layer = document.createElement('canvas');
    layer.width = ctx.canvas.width;
    layer.height = ctx.canvas.height;
    const gl = low ? null : layer.getContext('webgl', { depth: false, antialias: true });
    const rgba = new Map();
    let program,
      buffer,
      ready = false;
    function shader(kind, source) {
      const shader = gl.createShader(kind);
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      gl.attachShader(program, shader);
      gl.deleteShader(shader);
    }
    function init() {
      if (!gl || !gl.createProgram || gl.isContextLost()) return;
      program = gl.createProgram();
      shader(
        gl.VERTEX_SHADER,
        `
        attribute vec3 vertex;
        attribute vec4 paint;
        varying lowp vec4 color;
        void main() {
          gl_Position = vec4(vertex.xy,0.,vertex.z);
          color = paint;
        }`
      );
      shader(
        gl.FRAGMENT_SHADER,
        `
        varying lowp vec4 color;
        void main() { gl_FragColor = color; }`
      );
      gl.linkProgram(program);
      if (!gl.getProgramParameter(program, gl.LINK_STATUS)) return;
      gl.useProgram(program);
      buffer = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
      function attr(name, size, offset) {
        const index = gl.getAttribLocation(program, name);
        gl.enableVertexAttribArray(index);
        gl.vertexAttribPointer(index, size, gl.FLOAT, false, 28, offset);
      }
      attr('vertex', 3, 0);
      attr('paint', 4, 12);
      gl.enable(gl.BLEND);
      gl.blendFuncSeparate(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
      ready = true;
    }
    if (gl) {
      layer.addEventListener(
        'webglcontextlost',
        (e) => {
          e.preventDefault();
          ready = false;
        },
        { signal }
      );
      layer.addEventListener('webglcontextrestored', init, { signal });
      signal.addEventListener('abort', () => {
        if (buffer) gl.deleteBuffer(buffer);
        if (program) gl.deleteProgram(program);
        gl.getExtension?.('WEBGL_lose_context')?.loseContext();
      });
      init();
    }
    let data = new Float32Array(7 * 12000),
      used = 0;
    function vertex(p, color, alpha) {
      data[used++] = p[0];
      data[used++] = p[1];
      data[used++] = p[2];
      data[used++] = color[0];
      data[used++] = color[1];
      data[used++] = color[2];
      data[used++] = alpha;
    }
    function poly(paint, ...points) {
      if (!ready) {
        ctx.fillStyle = paint;
        ctx.beginPath();
        for (const [x, y, z] of points) ctx.lineTo(480 * (1 + x / z), 264 * (1 - y / z));
        ctx.closePath();
        if (paint.length === 7 && ctx.globalAlpha === 1) {
          ctx.lineWidth = 0.55;
          ctx.strokeStyle = paint;
          ctx.stroke();
        }
        ctx.fill();
        return;
      }
      if (!rgba.has(paint))
        rgba.set(
          paint,
          [1, 3, 5, 7].map((i) => parseInt(paint.slice(i, i + 2) || 'ff', 16) / 255)
        );
      const color = rgba.get(paint),
        alpha = color[3] * ctx.globalAlpha;
      const required = used + 21 * (points.length - 2);
      if (required > data.length) {
        const larger = new Float32Array(data.length * 2);
        larger.set(data);
        data = larger;
      }
      for (let i = 2; i < points.length; i++) {
        vertex(points[0], color, alpha);
        vertex(points[i - 1], color, alpha);
        vertex(points[i], color, alpha);
      }
    }
    function flush() {
      if (ready) {
        gl.clear(gl.COLOR_BUFFER_BIT);
        gl.bufferData(gl.ARRAY_BUFFER, data.subarray(0, used), gl.STREAM_DRAW);
        gl.drawArrays(gl.TRIANGLES, 0, used / 7);
        ctx.drawImage(layer, 0, 0, 960, 528);
      }
      used = 0;
    }
    return { poly, flush };
  }

  function renderer(canvas, project, options, signal) {
    const low = options.detail === 'low',
      scale = low ? 2 / 3 : 1;
    canvas.width = 960 * scale;
    canvas.height = 528 * scale;
    const ctx = canvas.getContext('2d', { alpha: false });
    ctx.scale(scale, scale);
    const { poly, flush } = graphics(ctx, low, signal);
    const reduced =
      options.reducedMotion || globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
    let previous;
    const sky = document.createElement('canvas');
    sky.width = 960;
    sky.height = 528;
    const hash = (x) => Math.abs(Math.sin(x * 45.87 + project.seed) * 111.33) % 1;
    function horizon(level) {
      const c = sky.getContext('2d');
      const colors = skies[level % skies.length];
      const gradient = c.createLinearGradient(0, 0, 0, 218);
      [0, 0.5, 0.87, 1].forEach((stop, i) => gradient.addColorStop(stop, colors[i]));
      c.fillStyle = gradient;
      c.fillRect(0, 0, 960, 528);
      for (let i = 0; i < 45; i++) {
        c.fillStyle = '#ffe7b1aa';
        c.fillRect(960 * hash(42 + i), 110 * hash(145 + i), 2, 2);
      }
      c.fillStyle = colors[3];
      c.beginPath();
      c.arc(490, 137, 55, 0, Math.PI * 2);
      c.fill();
      for (let j = 0; j < 3; j++) {
        c.fillStyle = colors[4 + j];
        c.beginPath();
        c.moveTo(0, 528);
        for (let i = -1; i < 16; i++) {
          const x = i * 76,
            y = 167 + j * 16 - hash(i + j * 42) * 31;
          c.lineTo(x, y + 22);
          c.lineTo(x + 22, y);
          c.lineTo(x + 56, y);
          c.lineTo(x + 76, y + 19);
        }
        c.lineTo(960, 528);
        c.fill();
      }
    }
    let eyeX, eyeY, eyeZ, heading, pitch;
    function projectPoint(x, y, z) {
      const depth = z - eyeZ;
      return [
        (x - eyeX - depth * heading) * 0.94,
        depth * 0.32 + (y - eyeY - depth * pitch) * 1.71,
        depth,
      ];
    }
    const point = (p, side, x, y = 0) =>
      projectPoint(p.x + side * p.split + x, p.y + (side < 0 ? p.rise : 0) + y, p.z);
    function strip(a, b, detail) {
      const floor = (v, side) => projectPoint(v.x + side * 70, v.y - 0.08, v.z);
      poly('#dc704b', floor(a, -1), floor(a, 1), floor(b, 1), floor(b, -1));
      for (const side of [-1, 1]) {
        const near = (x, y = 0) => point(a, side, side * x, y);
        const far = (x, y = 0) => point(b, side, side * x, y);
        const band = (color, x, y) => poly(color, near(x), near(y), far(y), far(x));
        if (side < 0 && (a.rise || b.rise))
          poly('#48203e', near(0), far(0), far(0, -b.rise), near(0, -a.rise));
        band('#342b48', 0, 4.38);
        band('#543450', 3.64, 4.38);
        band(Math.floor(a.z / 6) % 2 ? '#ff8658' : '#ffedaf', 4.18, 4.38);
        if (a.split || Math.floor(a.z / 6) % 2) band('#ebb49b', 0, 0.05);
        if (a.split && side < 0 && a.z % 12 === 0) {
          for (const d of [-1, 1])
            poly('#5afbe3', near(2 + d * 1.34), far(2), far(2 + d * 0.55), near(2 + d * 1.9));
        }
        const cliff = (v) => {
          const id = Math.floor((v.z + side * 20) / 27);
          const d = 9 + v.split + hash(id) * 10;
          const top = 2 + hash(id * side + 6) ** 2 * 17;
          const p = (x, y) => projectPoint(v.x + side * (x + d), v.y + y, v.z);
          return detail
            ? [
                p(-1, -0.1),
                p(1, top * 0.19),
                p(1.3, top * 0.25),
                p(3, top * 0.84),
                p(3.4, top * 0.92),
                p(4, top),
              ]
            : [p(-1, -0.1), p(1.3, top * 0.25), p(4, top)];
        };
        const l = cliff(a),
          r = cliff(b),
          colors = sandstone[side < 0 ? 0 : 1];
        for (let j = 0; j < l.length - 1; j++) {
          poly(colors[detail ? j : 3 * j], l[j], r[j], r[j + 1], l[j + 1]);
          if (detail && hash(a.z * side) > 0.57) poly('#43163536', l[j], r[j], r[j + 1]);
        }
        if (detail && hash(a.z * side * 0.379) > 0.82) {
          // Triangulate the trunk and arms separately for the concave silhouette.
          const pts = cactus.map(([x, y]) => near(5.6 + hash(a.z) * 2 + x, y));
          for (const indices of [
            [0, 6, 9, 15],
            [6, 7, 8, 9],
            [1, 2, 5, 6],
            [2, 3, 4, 5],
            [9, 10, 13, 14],
            [10, 11, 12, 13],
          ])
            poly('#36213e', ...indices.map((i) => pts[i]));
        }
      }
    }
    function marker(m, p, frame) {
      const x = position(m, frame) / 600,
        w = m.width / 20;
      const at = (offset, y) => point(p, x < 0 ? -1 : 1, x + offset, y);
      const box = (color, l, r, base, top) =>
        poly(color, at(l, base), at(r, base), at(r, top), at(l, top));
      if (m.kind === 'gate') {
        box('#75ffe838', -w, w, 0, 2.6);
        for (const d of [-1, 1]) {
          box('#76ffe0', d * w, d * (w + 0.19), 0, 2.8);
          poly('#fff3b8', at(d * w, 2.4), at(d * (w + 0.19), 2.8), at(d * (w - 0.64), 2.8));
        }
        box('#faffd8', -w, w, 0, 0.09);
      } else if (m.kind === 'checkpoint') {
        box('#d5fcff', -w, w, 0, 0.15);
        box('#ffffff', w - 0.11, w, 0, 2.5);
        box('#386cba', w - 1.4, w, 1.55, 2.5);
        box('#fffaff', w - 0.79, w - 0.61, 1.72, 2.33);
        box('#fffaff', w - 1.02, w - 0.38, 1.93, 2.12);
      } else if (m.kind === 'hazard') {
        box('#381533', -w, w, 0, 1.5);
        box('#ff4253', -w, w, 0.2, 1.36);
        for (let i = 0; i < 3; i++) {
          const l = w * (i * 0.67 - 1);
          poly(
            '#fff5d1',
            at(l, 0.2),
            at(l + w * 0.31, 0.2),
            at(l + w * 0.65, 1.36),
            at(l + w * 0.34, 1.36)
          );
        }
      } else {
        box('#ffbc40', -w, w, 0, 0.08);
        poly('#ffb143', at(0, 0.44), at(-0.57, 1.27), at(0, 2.1), at(0.57, 1.27));
        poly('#fff7aa', at(0, 0.44), at(-0.57, 1.27), at(0, 2.1));
      }
    }
    function glider(x, y, z, bank) {
      const p = (dx, dy, dz) => projectPoint(x + dx, y + dy + bank * dx, z + dz);
      poly('#1b112caa', p(-1.2, 0, -0.4), p(-0.5, 0, 1.15), p(0.5, 0, 1.15), p(1.2, 0, -0.4));
      for (const side of [-1, 1]) {
        const v = (dx, y, dz) => p(side * dx, y, dz);
        poly('#ff8b40', v(0, 0.48, 1.8), v(1.24, 0.66, -0.69), v(0.21, 0.44, -0.8));
        poly('#ffe5ab', v(0.34, 0.65, 0.95), v(1.24, 0.66, -0.69), v(0.93, 0.65, -0.63));
        poly('#bc3841', v(0.85, 0.47, -0.64), v(1.24, 0.66, -0.69), v(1.32, 1.2, -0.88));
        poly('#272047', v(0, 0.92, 0.43), v(0.46, 0.61, -0.62), v(0, 0.46, -0.82));
        poly('#56d7cd', v(0, 0.92, 0.43), v(0.32, 0.74, -0.2), v(0, 0.8, -0.31));
        poly('#79ffe9', v(0.49, 0.56, -0.75), v(0.91, 0.56, -0.75), v(0.73, 0.45, -1.5));
        poly('#fffae0', v(0.52, 0.56, -0.75), v(0.89, 0.56, -0.75), v(0.71, 0.5, -1.13));
      }
    }
    function scene(s) {
      const l = s.course,
        z = s.z / 600,
        offset = s.x / 600;
      const steady = reduced || l.camera === 'steady';
      const base = sample(l, z),
        ahead = sample(l, z + 18);
      const x = base.x + base.split * s.route + offset;
      const y = base.y + (s.route < 0 ? base.rise : 0);
      heading = steady ? 0 : (ahead.x - base.x) / 36;
      pitch = steady ? -0.09 : clamp((ahead.y - base.y) / 18, -0.21, 0);
      eyeX = x - offset * 0.61 - heading * 9;
      eyeY = y + 3.96 - pitch * 9;
      eyeZ = z - 9;
      const step = low ? 6 : 3;
      const count = low ? 20 : 56;
      const start = Math.floor(z / step) * step;
      let b = sample(l, start + count * step);
      for (let i = count - 1; i >= -1; i--) {
        const a = sample(l, start + i * step);
        ctx.globalAlpha = clamp((count - i) / (count * 0.36), 0, 1);
        strip(a, b, !low && i < 36);
        if (s.finish / 600 >= a.z && s.finish / 600 < b.z) {
          const flag = sample(l, s.finish / 600);
          for (let row = 0; row < 2; row++) {
            for (let col = -8; col < 8; col++) {
              const check = (j, k) => projectPoint(flag.x + j * 0.53, flag.y, flag.z + k * 0.53);
              poly(
                (row + col) % 2 ? '#fff7cd' : '#190e31',
                check(col, row),
                check(col + 1, row),
                check(col + 1, row + 1),
                check(col, row + 1)
              );
            }
          }
          for (const d of [-1, 1]) {
            const post = (x, y) => point(flag, 1, d * x, y);
            poly('#fff2b7', post(4, 0), post(4.18, 0), post(4.18, 3.7), post(4, 3.7));
            poly('#e2374f', post(0, 3), post(4, 3), post(4, 3.7), post(0, 3.7));
          }
        }
        for (let j = l.markers.length - 1; j >= 0; j--) {
          const m = l.markers[j];
          if (m.z >= z && m.z >= a.z && m.z < b.z) marker(m, sample(l, m.z), s.frame);
        }
        b = a;
      }
      ctx.globalAlpha = 1;
      glider(x, y, z, steady ? 0 : -s.vx * 0.003);
      flush();
    }
    function rect(color, x, y, w, h) {
      ctx.fillStyle = color;
      ctx.fillRect(x, y, w, h);
    }
    function label(text, x, y, size, color = '#fff6d8', max = 900, align = 'center') {
      ctx.fillStyle = color;
      ctx.font = 'bold ' + size + 'px system-ui,sans-serif';
      ctx.textBaseline = 'middle';
      ctx.textAlign = align;
      ctx.fillText(text, x, y, max);
    }
    return (s, input, paused) => {
      if (previous !== s.level) horizon((previous = s.level));
      ctx.drawImage(sky, 0, 0);
      scene(s);
      const l = s.course;
      const next = l.markers.find((m) => m.kind === 'gate' && m.z * 600 > s.z);
      const time = (s.timed ? s.remaining : s.frame) / 60;
      const buttons = (options.controls ?? l.controls) === 'buttons';
      rect('#190f30ed', 0, 0, 960, 52);
      rect('#ffbe60', 0, 49, (960 * s.z) / s.finish, 3);
      label(l.name, 18, 25, 25, '#fff6d8', 210, 'left');
      label(s.gates + '/' + s.gateCount + ' gates', 326, 25, 23);
      label(l.clean ? 'No hits' : '♥ '.repeat(3 - s.deaths), 504, 25, 23, '#ff9b9f');
      label(Math.ceil((s.finish - s.z) / 600) + ' m', 688, 25, 23, '#acfdfa');
      label(time.toFixed(1) + ' s', 938, 25, 26, '#ffcc6c', 132, 'right');
      const hint = s.timed ? project.challenge.objective : l.hint;
      const notice =
        s.tick < s.until
          ? s.notice
          : s.frame < 205
            ? hint
            : l.fork && s.z < 600 * l.fork.start
              ? '← Boost    ·    Checkpoint →'
              : next
                ? 'Gate ' + (s.gates + 1) + '    ' + Math.ceil(next.z - s.z / 600) + ' m'
                : 'Finish ahead';
      rect('#190f30b8', 173, 65, 614, 38);
      label(notice, 480, 83, 21, '#fffbe3', 590);
      // Instrument strip maps the next gate and the glider onto the same ruler.
      rect('#140e2fda', 320, 415, 320, 23);
      if (next) rect('#2ebcb4', 480 + 4 * next.x - 2 * next.width, 419, 4 * next.width, 15);
      rect('#fff4bc', 476 + s.x / 15, 413, 8, 27);
      if (buttons) {
        for (const [i, bit] of [1, 4, 2].entries()) {
          rect(input & bit ? '#146561' : '#160f2ddf', i * 320 + 2, 450, 316, 76);
          label(['←', 'Brake', '→'][i], i * 320 + 160, 486, 32);
        }
      } else {
        rect('#170f31db', 0, 450, 960, 78);
        label('←    Drag to steer    →', 385, 487, 27);
        rect(input & 4 ? '#146561' : '#693749', 784, 450, 176, 78);
        label('Brake', 872, 487, 26);
      }
      if (paused || s.status !== 'playing') {
        rect('#180b2fdc', 0, 0, 960, 528);
        const playing = s.status === 'playing';
        label(
          playing ? 'Paused' : s.status === 'won' ? 'Pass cleared!' : 'Try again',
          480,
          208,
          50
        );
        label(playing ? hint : s.notice + '  ·  ' + s.score + ' points', 480, 273, 25, '#8ffdeb');
        if (!playing && !s.timed) label('Tap or press R to retry', 480, 334, 23);
      }
    };
  }
  function startKit(canvas, project, options = {}) {
    const timed = options.challenge === true;
    let paused = !!options.paused,
      muted = options.muted !== false,
      disposed = false;
    let audio,
      last,
      request,
      elapsed = 0,
      pulse = 0;
    const touches = new Map(),
      keys = new Map();
    const controls = {
      ArrowLeft: 1,
      ArrowRight: 2,
      KeyA: 1,
      KeyD: 2,
      Space: 4,
      ArrowDown: 4,
      KeyS: 4,
    };
    const listeners = new AbortController();
    function audioChanged() {
      if (!disposed) options.onAudioChange?.(audio?.state);
    }
    // Short effect envelopes. No audio nodes or clocks are created before a gesture.
    function unlock() {
      if (!muted && !paused && globalThis.AudioContext) {
        try {
          if (!audio) {
            audio = new AudioContext();
            audio.onstatechange = audioChanged;
            audioChanged();
          }
          if (audio.state === 'suspended') void audio.resume().catch(() => {});
        } catch {
          if (!audio) options.onAudioChange?.('unavailable');
        }
      }
    }
    function effect(name) {
      if (paused || muted || audio?.state !== 'running') return;
      const hz = { gate: 390, light: 720, flag: 475, fall: 165, won: 560, lost: 118 }[name];
      const time = audio.currentTime,
        osc = audio.createOscillator(),
        gain = audio.createGain();
      osc.type = 'triangle';
      osc.frequency.setValueAtTime(hz, time);
      osc.frequency.exponentialRampToValueAtTime(
        hz * (name === 'fall' || name === 'lost' ? 0.45 : 1.8),
        time + 0.13
      );
      gain.gain.setValueAtTime(0.048, time);
      gain.gain.exponentialRampToValueAtTime(0.0001, time + 0.16);
      osc.connect(gain).connect(audio.destination);
      osc.start();
      osc.stop(time + 0.17);
    }
    function silence() {
      if (!audio) return;
      audio.onstatechange = null;
      void audio.close().catch(() => {});
      audio = undefined;
      audioChanged();
    }
    const fresh = (progress) =>
      simulation(project, {
        challenge: timed,
        onFinish: options.onFinish,
        effect,
        ...(timed
          ? {}
          : { progress, level: options.level, spawn: options.spawn, onSave: options.onSave }),
      });
    let game = fresh(timed ? undefined : options.progress);
    const paint = renderer(canvas, project, options, listeners.signal);
    const mask = () => {
      let held = 0;
      for (const bit of keys.values()) held |= bit;
      for (const bit of touches.values()) {
        if (bit & 8) held = (held & 4) | bit;
        else held |= bit;
      }
      return held;
    };
    const clear = () => {
      keys.clear();
      touches.clear();
      pulse = 0;
    };
    const running = () => !paused && !disposed && game.state.status === 'playing';
    function frame(now) {
      if (!running()) return;
      const attempt = game;
      // Drop large scheduling gaps and cap catch-up at six steps per paint.
      elapsed += Math.min(100, Math.max(0, now - (last ?? now))) * 60;
      last = now;
      while (elapsed >= 1000 && running()) {
        elapsed -= 1000;
        game.step(mask() | pulse);
        if (attempt !== game) return;
        pulse = 0;
      }
      if (disposed) return;
      paint(game.state, mask(), paused);
      if (running()) request = requestAnimationFrame(frame);
    }
    function reset() {
      clear();
      last = undefined;
      elapsed = 0;
      cancelAnimationFrame(request);
      paint(game.state, 0, paused);
      if (running()) request = requestAnimationFrame(frame);
    }
    function restart() {
      if (disposed) return;
      game = fresh(
        timed || options.level || options.spawn
          ? undefined
          : {
              schema: project.progression,
              level: game.state.status === 'won' ? project.levels[0].id : game.state.course.id,
            }
      );
      reset();
    }
    function listen(target, event, fn) {
      target.addEventListener(event, fn, { signal: listeners.signal });
    }
    canvas.tabIndex = 0;
    canvas.style.touchAction = 'none';
    canvas.setAttribute(
      'aria-label',
      'Ember Pass. Steer with arrows or A and D. Brake with Space.' +
        (timed ? '' : ' Restart with R.')
    );
    listen(window, 'blur', clear);
    listen(window, 'keydown', (e) => {
      if (
        paused ||
        e.altKey ||
        e.ctrlKey ||
        e.metaKey ||
        e.target?.matches?.('button,a,input,select,textarea')
      )
        return;
      if (!timed && e.code === 'KeyR' && !e.repeat) {
        restart();
        return;
      }
      if (!Object.hasOwn(controls, e.code)) return;
      e.preventDefault();
      if (e.repeat) return;
      unlock();
      keys.set(e.code, controls[e.code]);
      pulse |= controls[e.code];
    });
    listen(window, 'keyup', (e) => keys.delete(e.code));
    // Map through the letterboxing used by the embed, with wide hit areas for thumbs.
    function point(e) {
      const box = canvas.getBoundingClientRect();
      const scale = Math.min(box.width / 960, box.height / 528);
      const x = (e.clientX - box.left - box.width / 2) / scale + 480;
      const y = (e.clientY - box.top - box.height / 2) / scale + 264;
      if (x < 0 || x > 960 || y < 0 || y > 528) return 0;
      if ((options.controls ?? game.state.course.controls) === 'buttons')
        return x < 320 ? 1 : x < 640 ? 4 : 2;
      if (y >= 440 && x >= 784) return 4;
      return 8 | (Math.round(clamp((x - 480) / 8, -40, 40) + 40) << 4);
    }
    listen(canvas, 'pointerdown', (e) => {
      if (paused || e.button !== 0) return;
      const bit = point(e);
      if (!bit) return;
      e.preventDefault();
      canvas.focus({ preventScroll: true });
      if (!running()) {
        if (!timed) restart();
        return;
      }
      if (touches.size >= 4) return;
      unlock();
      canvas.setPointerCapture(e.pointerId);
      touches.set(e.pointerId, bit);
      pulse = bit;
    });
    listen(canvas, 'pointermove', (e) => {
      if (touches.has(e.pointerId)) {
        pulse = 0;
        touches.set(e.pointerId, point(e));
      }
    });
    for (const name of ['pointercancel', 'lostpointercapture', 'pointerup']) {
      listen(canvas, name, (e) => {
        if (name === 'pointercancel') pulse = 0;
        touches.delete(e.pointerId);
      });
    }
    reset();
    return {
      restart,
      pause(value) {
        if (disposed || paused === !!value) return;
        paused = !!value;
        if (paused) silence();
        reset();
      },
      mute(value) {
        if (disposed) return;
        muted = !!value;
        if (muted) silence();
      },
      dispose() {
        disposed = true;
        cancelAnimationFrame(request);
        clear();
        silence();
        listeners.abort();
      },
    };
  }
  globalThis.startKit = startKit;
})();
