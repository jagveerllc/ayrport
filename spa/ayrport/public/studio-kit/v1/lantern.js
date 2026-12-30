/**
 * Ayrport game SDK · Lantern v1
 * Copyright (C) 2026 The Ayrport Authors
 * SPDX-License-Identifier: Apache-2.0
 *
 * This classic script runs in either isolated player. No dynamic code or network access.
 */
(() => {
  'use strict';
  // Original pixel sprites. The starter's art digest covers the bytes inside these markers.
  // ART START
  const palette = {
    k: '#152038', w: '#fff0d1', m: '#7af8c7', s: '#2da692',
    r: '#ee693e', y: '#ffbf50', a: '#aa422f', l: '#fffbaa',
  };
  const courier = [
    '..kk......kk..',
    '..krk....krk..',
    '..kyrrrrrryk..',
    '..kryyyyyyrk..',
    '.kryyyyyyyyrk.',
    '.krrwwwwwwwrk.',
    '..kwwkwwwkwwk.',
    '..kwwwrrrwwk..',
    'kkksmmmmmmk...',
    '.kmmsrrrrrk...',
    'ksskkryyyrk...',
    '....kawwwak...',
    '....kkk.kkk...',
  ];
  const lantern = [
    '...kkk...',
    '..k...k..',
    '.kyyyyyk.',
    '..kaark..',
    '.kryyyrk.',
    '.kylwlyk.',
    '.klwwwlk.',
    '.kylwlyk.',
    '.kryyyrk.',
    '..kaaak..',
    '.kyyyyyk.',
    '....r....',
  ];
  // ART END
  const art = '6332cdbe643a6f60bf697011427dda4a044683cae9ef984c79053a669737937d';

  // Never trust a caller's editor checks. Limit work before copying or iterating any lists.
  const number = (n, low, high) => Number.isInteger(n) && n >= low && n <= high;
  const shape = (item, keys) =>
    item &&
    typeof item === 'object' &&
    !Array.isArray(item) &&
    Object.keys(item).length === keys.length &&
    keys.every((k) => Object.hasOwn(item, k));
  const at = (p) => p && number(p.x, 0, 19) && number(p.y, 0, 9);
  const id = (s) => typeof s === 'string' && /^[a-z][a-z0-9-]{0,31}$/.test(s);
  const line = (s, n) => typeof s === 'string' && s.length <= n && !/[\p{Cc}\p{Zl}\p{Zp}]/u.test(s);
  const list = (a, min, max) =>
    Array.isArray(a) &&
    number(a.length, min, max) &&
    Array.from(a).every((item) => id(item?.id)) &&
    new Set(a.map((item) => item.id)).size === a.length;
  const kinds = ['spawn', 'exit', 'door', 'plate', 'platform', 'checkpoint', 'lantern'];
  function validRoom(l) {
    if (
      !shape(l, ['id', 'name', 'hint', 'tiles', 'entities', 'rules']) ||
      !line(l.name, 40) ||
      !l.name.trim() ||
      !line(l.hint, 140) ||
      !Array.isArray(l.tiles) ||
      l.tiles.length !== 10 ||
      !Array.from(l.tiles).every((row) => typeof row === 'string' && /^[.#]{20}$/.test(row)) ||
      !list(l.entities, 2, 40) ||
      !list(l.rules, 0, 16)
    )
      return false;
    const of = (k) => l.entities.filter((e) => e.kind === k);
    const open = (e) => at(e) && l.tiles[e.y][e.x] === '.';
    const positions = new Set();
    for (const e of l.entities) {
      const path = e.kind === 'platform';
      if (
        !shape(e, path ? ['id', 'x', 'y', 'kind', 'to'] : ['id', 'x', 'y', 'kind']) ||
        !kinds.includes(e.kind) ||
        !open(e) ||
        positions.has(e.y * 20 + e.x) ||
        (path && (!shape(e.to, ['x', 'y']) || !open(e.to) || (e.x === e.to.x && e.y === e.to.y)))
      )
        return false;
      positions.add(e.y * 20 + e.x);
    }
    return (
      of('spawn').length === 1 &&
      of('exit').length === 1 &&
      of('door').every((e) => l.rules.some((r) => r.door === e.id)) &&
      l.rules.every((r) => {
        const fields = ['id', 'trigger', 'count', 'door', 'seconds'];
        if (r.trigger === 'plate') fields.push('source');
        return (
          shape(r, fields) &&
          of('door').some((e) => e.id === r.door) &&
          number(r.seconds, 0, 60) &&
          (r.trigger === 'plate'
            ? r.count === 1 && of('plate').some((e) => e.id === r.source)
            : r.trigger === 'collect' && number(r.count, 1, Math.min(9, of('lantern').length)))
        );
      })
    );
  }
  function valid(p) {
    const c = p?.challenge,
      b = p?.bindings;
    return !!(
      shape(p, [
        'format',
        'kit',
        'simulation',
        'assets',
        'seed',
        'bindings',
        'progression',
        'jump',
        'challenge',
        'levels',
      ]) &&
      p.format === 'game/project.v1' &&
      p.kit === 'lantern-v1' &&
      p.simulation === 1 &&
      p.progression === 'checkpoint.v1' &&
      number(p.seed, 0, 4294967295) &&
      number(p.jump, 8, 16) &&
      shape(p.assets, ['art']) &&
      p.assets.art === art &&
      shape(b, ['left', 'right', 'jump', 'restart']) &&
      b.left === 'ArrowLeft' &&
      b.right === 'ArrowRight' &&
      b.jump === 'Space' &&
      b.restart === 'KeyR' &&
      shape(c, ['level', 'slug', 'objective', 'seconds']) &&
      line(c.slug, 64) &&
      /^[a-z0-9]+(-[a-z0-9]+)*$/.test(c.slug) &&
      line(c.objective, 200) &&
      c.objective.trim() &&
      number(c.seconds, 5, 120) &&
      list(p.levels, 1, 8) &&
      p.levels.some((l) => l.id === c.level) &&
      p.levels.every(validRoom)
    );
  }

  // Fixed integer units (96 per cell). Only presentation ever uses elapsed wall time.
  const cell = 96,
    half = 28,
    height = 78;
  const grid = (n) => Math.floor(n / cell);
  function route(e, tick) {
    const dx = e.to.x - e.x,
      dy = e.to.y - e.y;
    const period = Math.max(Math.abs(dx), Math.abs(dy)) * 32;
    const t = period - Math.abs((tick % (period * 2)) - period);
    return {
      id: e.id,
      x: e.x * cell + Math.trunc((dx * t * cell) / period),
      y: e.y * cell + Math.trunc((dy * t * cell) / period),
    };
  }
  function simulation(project, options = {}) {
    if (!valid(project)) throw Error('Check the rooms and rules in this Lantern v1 project.');
    const timed = options.challenge === true;
    const saved =
      !timed && !options.level && !options.spawn && options.progress?.schema === project.progression
        ? options.progress
        : null;
    const roomId = timed ? project.challenge.level : options.level;
    const index = (id) => project.levels.findIndex((l) => l.id === id);
    const first = roomId === undefined ? Math.max(0, index(saved?.level)) : index(roomId);
    const start = timed ? undefined : options.spawn;
    if (
      first < 0 ||
      (start !== undefined &&
        (!at(start) ||
          project.levels[first].tiles[start.y][start.x] !== '.' ||
          project.levels[first].entities.some(
            (e) => e.kind === 'door' && e.x === start.x && e.y === start.y
          )))
    ) {
      throw Error('Choose an empty starting cell in an existing room.');
    }
    const s = {
      timed,
      tick: 0,
      score: 0,
      remaining: timed ? project.challenge.seconds * 60 : 0,
      status: 'playing',
      deaths: 0,
    };
    let solids, platforms, pressed, buffer, grace, previousJump, ride;
    const center = (e) => e.x * cell + cell / 2;
    function spawn(point) {
      s.x = center(point);
      s.y = (point.y + 1) * cell;
      s.vy = 0;
      s.facing = 1;
      s.moving = false;
      grace = buffer = 0;
      ride = null;
      previousJump = false;
      pressed = new Set();
    }
    function enter(i, point, progress) {
      const l = project.levels[i];
      s.level = i;
      s.room = l;
      s.frame = 0;
      s.collected = new Set();
      s.open = new Map();
      s.platforms = [];
      solids = new Map();
      platforms = [];
      for (const e of l.entities) {
        if (e.kind === 'door') solids.set(e.y * 20 + e.x, e.id);
        if (e.kind === 'platform') platforms.push(e);
      }
      s.platforms = platforms.map((e) => route(e, 0));
      const restoring = l.id === progress?.level;
      const flag =
        restoring &&
        l.entities.find((e) => e.kind === 'checkpoint' && e.id === progress?.checkpoint);
      s.checkpoint = flag || point || l.entities.find((e) => e.kind === 'spawn');
      if (flag) {
        if (Array.isArray(progress.collected) && progress.collected.length <= 40) {
          for (const e of l.entities)
            if (e.kind === 'lantern' && progress.collected.includes(e.id)) s.collected.add(e.id);
        }
        if (Array.isArray(progress.open) && progress.open.length <= 16) {
          for (const rule of l.rules)
            if (!rule.seconds && progress.open.includes(rule.door)) s.open.set(rule.door, Infinity);
        }
        if (Array.isArray(progress.timers) && progress.timers.length <= 16) {
          for (const pair of progress.timers) {
            if (!Array.isArray(pair) || pair.length !== 2) continue;
            const [door, ticks] = pair;
            if (l.rules.some((r) => r.door === door && number(ticks, 1, r.seconds * 60))) {
              s.open.set(door, Math.max(s.open.get(door) || 0, s.tick + ticks));
            }
          }
        }
        // Older checkpoints saved the pickups but lost the timer. Return those
        // lights to the room so a closed gate can be triggered again.
        if (l.rules.some((r) =>
          r.trigger === 'collect' && s.collected.size >= r.count && !s.open.has(r.door)
        )) s.collected.clear();
        s.score = s.collected.size * 100;
      }
      spawn(s.checkpoint);
    }
    enter(first, start, saved);
    function save() {
      if (!timed)
        options.onSave?.({
          schema: project.progression,
          level: s.room.id,
          checkpoint: s.checkpoint.id,
          collected: [...s.collected],
          open: [...s.open.keys()].filter((id) => s.open.get(id) === Infinity),
          timers: [...s.open]
            .filter(([, until]) => Number.isFinite(until) && until > s.tick)
            .map(([door, until]) => [door, until - s.tick]),
        });
    }
    const sound = (effect) => options.effect?.(effect);
    function finish(won) {
      s.status = won ? 'won' : 'lost';
      sound(s.status);
      options.onFinish?.({ won, score: s.score });
    }
    function solid(x, y) {
      if (x < 0 || x >= 20 || y < 0) return true;
      if (y >= 10) return false;
      const door = solids.get(y * 20 + x);
      return s.room.tiles[y][x] === '#' || (door !== undefined && !s.open.has(door));
    }
    function sideways(dx) {
      if (!dx) return;
      const x = grid(s.x + dx + (dx > 0 ? half - 1 : -half));
      if (solid(x, grid(s.y - height)) || solid(x, grid(s.y - 1)))
        s.x = dx > 0 ? x * cell - half : (x + 1) * cell + half;
      else s.x += dx;
    }
    const above = (p) => s.x + half > p.x && s.x - half < p.x + cell;
    function move(input) {
      const previous = s.platforms;
      s.platforms = platforms.map((e) => route(e, s.frame));
      if (ride !== null) {
        const p = s.platforms[ride];
        sideways(p.x - previous[ride].x);
        if (
          !solid(grid(s.x - half), grid(p.y - height)) &&
          !solid(grid(s.x + half - 1), grid(p.y - height))
        )
          s.y = p.y;
      }
      const dx = (Number(!!(input & 2)) - Number(!!(input & 1))) * 10;
      s.moving = !!dx;
      if (dx) s.facing = Math.sign(dx);
      const jumping = !!(input & 4);
      if (jumping && !previousJump) buffer = 7;
      previousJump = jumping;
      const left = grid(s.x - half),
        right = grid(s.x + half - 1);
      if (
        s.vy >= 0 &&
        (solid(left, grid(s.y)) ||
          solid(right, grid(s.y)) ||
          s.platforms.some((p) => above(p) && p.y === s.y))
      )
        grace = 5;
      if (grace && buffer) {
        s.vy = -2 * project.jump;
        grace = buffer = 0;
        sound('jump');
      }
      grace = Math.max(0, grace - 1);
      buffer = Math.max(0, buffer - 1);
      sideways(dx);
      // Platforms are one-way surfaces. Test the swept feet against the old and new top.
      ride = null;
      const down = s.vy >= 0,
        next = s.y + s.vy,
        row = grid(down ? next : next - height);
      if (solid(grid(s.x - half), row) || solid(grid(s.x + half - 1), row)) {
        s.y = down ? row * cell : (row + 1) * cell + height;
        s.vy = 0;
      } else {
        const landing = s.platforms.findIndex(
          (p, i) => above(p) && (s.y <= previous[i].y || s.y === p.y) && next >= p.y && down
        );
        if (landing >= 0) {
          ride = landing;
          s.y = s.platforms[landing].y;
          s.vy = 0;
        } else {
          s.y = next;
          s.vy = Math.min(36, s.vy + 1);
        }
      }
    }

    const touching = (e) =>
      Math.abs(s.x - center(e)) < half + cell / 2 &&
      s.y > e.y * cell &&
      s.y - height < (e.y + 1) * cell;
    function step(input = 0) {
      if (s.status !== 'playing') return;
      s.tick++;
      s.frame++;
      if (timed && --s.remaining === 0) {
        finish(false);
        return;
      }
      for (const [id, until] of s.open) {
        if (until > s.tick) continue;
        const door = s.room.entities.find((e) => e.id === id);
        if (touching(door)) continue;
        s.open.delete(id);
        if (s.room.rules.some((r) => r.door === id && r.trigger === 'collect')) {
          s.score -= s.collected.size * 100;
          s.collected.clear();
        }
      }
      move(input);
      if (s.y - height >= 10 * cell) {
        s.deaths++;
        if (s.deaths >= 3) {
          finish(false);
          return;
        }
        spawn(s.checkpoint);
        sound('fall');
        return;
      }
      const plates = new Set();
      let collect = false,
        exit = false,
        checkpoint = false;
      for (const e of s.room.entities) {
        if (!touching(e)) continue;
        if (e.kind === 'plate' && Math.abs(s.y - (e.y + 1) * cell) <= 10) plates.add(e.id);
        if (e.kind === 'checkpoint' && e.id !== s.checkpoint.id) {
          s.checkpoint = e;
          checkpoint = true;
          sound('flag');
        }
        if (e.kind === 'lantern' && !s.collected.has(e.id)) {
          s.collected.add(e.id);
          collect = true;
          s.score += 100;
          sound('light');
        }
        if (e.kind === 'exit') exit = true;
      }
      // No recursion, dynamic objects or tick queues. Each rule fires at most once here.
      for (const r of s.room.rules) {
        if (
          r.trigger === 'plate'
            ? plates.has(r.source) && !pressed.has(r.source)
            : collect && s.collected.size >= r.count
        ) {
          s.open.set(
            r.door,
            Math.max(s.open.get(r.door) || 0, r.seconds ? s.tick + r.seconds * 60 : Infinity)
          );
          sound('open');
        }
      }
      pressed = plates;
      if (checkpoint) save();
      if (exit) {
        s.score += 500;
        if (timed || s.level + 1 === project.levels.length) finish(true);
        else {
          enter(s.level + 1);
          sound('flag');
          save();
        }
      }
    }
    return { state: s, step };
  }

  if (typeof module === 'object' && module.exports) module.exports = { valid, simulation };

  // A seeded paper-cut skyline. Paint the static layers once per room.
  function renderer(canvas, project, reduced) {
    canvas.width = 960;
    canvas.height = 528;
    const ctx = canvas.getContext('2d', { alpha: false });
    const scene = document.createElement('canvas');
    scene.width = 960;
    scene.height = 528;
    let c = ctx,
      cached;
    const rect = (x, y, w, h, fill) => {
      c.fillStyle = fill;
      c.fillRect(Math.round(x), Math.round(y), w, h);
    };
    const poly = (color, ...points) => {
      c.beginPath();
      for (let i = 0; i < points.length; i += 2) c.lineTo(points[i], points[i + 1]);
      c.closePath();
      c.fillStyle = color;
      c.fill();
    };
    const disc = (x, y, r, fill) => {
      c.fillStyle = fill;
      c.beginPath();
      c.arc(x, y, r, 0, 2 * Math.PI);
      c.fill();
    };
    const halo = (x, y, r, color) => {
      const light = c.createRadialGradient(x, y, 0, x, y, r);
      light.addColorStop(0, color + 'a0');
      light.addColorStop(1, color + '00');
      disc(x, y, r, light);
    };
    const text = (value, x, y, size, color, align = 'left', width = 960) => {
      c.fillStyle = color;
      c.font = 'bold ' + size + 'px system-ui,sans-serif';
      c.textBaseline = 'middle';
      c.textAlign = align;
      c.fillText(value, x, y, width);
    };
    const sprite = (rows, x, y, px = 3) => {
      rows.forEach((row, j) => {
        for (let i = 0; i < row.length; i++) {
          const color = palette[row[i]];
          if (color) rect(x + i * px, y + j * px, px, px, color);
        }
      });
    };
    function landscape(s) {
      c = scene.getContext('2d');
      let seed = project.seed + s.level;
      const random = (n) => {
        seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
        return Math.floor((seed * n) / 4294967296);
      };
      const sky = c.createLinearGradient(0, 48, 0, 490);
      const evening = s.level % 2;
      sky.addColorStop(0, evening ? '#241846' : '#10203f');
      sky.addColorStop(0.52, evening ? '#9b5385' : '#265c80');
      sky.addColorStop(0.85, evening ? '#ffae6c' : '#ffa17a');
      sky.addColorStop(1, '#db6685');
      rect(0, 0, 960, 528, sky);
      for (let i = 0; i < 160; i++) {
        const x = random(960),
          y = 50 + random(240);
        rect(x, y, 2, 2, '#fff8dcaa');
        if (i % 12 === 0) {
          rect(x - 3, y, 8, 2, '#ffeba2');
          rect(x, y - 3, 2, 8, '#ffeba2');
        }
      }
      const mx = evening ? 190 : 746;
      halo(mx, 151, 148, '#efa17e');
      disc(mx, 151, 63, '#ffedc428');
      disc(mx, 151, 54, '#ffedc42f');
      disc(mx, 151, 45, '#fff1bb');
      for (let i = 0; i < 14; i++) {
        const x = random(1060) - 100,
          y = 140 + random(168);
        rect(x, y, 55 + random(134), 3, '#ffd7b941');
        rect(x + 15, y - 4, 21 + random(68), 4, '#ffd7b924');
      }
      for (let i = 0; i < 14; i++) {
        const x = i * 78 + random(60),
          y = 241 + random(88);
        poly(evening ? '#8c527b' : '#39577c', x - 181, 436, x, y, x + 148, 436);
        poly('#ffe9cc37', x - 40, y + 42, x, y, x + 22, y + 29, x - 3, y + 18, x - 14, y + 27);
      }
      // Lantern towers built up the mountainside.
      function tower(x, y, w, h, color) {
        rect(x - w / 2, y, w, h, color);
        for (let j = 8; j < h; j += 15) {
          for (let k = 4; k < w - 3; k += 8) {
            if (random(4) === 0) rect(x - w / 2 + k, y + j, 3, 6, '#ffc776ac');
          }
        }
        for (let i = 0; i < 3; i++) {
          const r = w * 0.86 - i * 5,
            t = y - i * 18;
          rect(x - r * 0.5, t - 6, r, 7, color);
          poly(
            color,
            x - r,
            t,
            x - r + 4,
            t + 6,
            x + r - 4,
            t + 6,
            x + r,
            t,
            x + 7,
            t - 11,
            x - 7,
            t - 11
          );
          rect(x - 8, t - 17, 16, 8, color);
          rect(x - 5, t - 16, 3, 5, '#ffce86');
        }
        poly(color, x - 10, y - 46, x, y - 70, x + 10, y - 46);
        rect(x - 1, y - 82, 2, 20, color);
        disc(x, y - 82, 3, '#ffe8b5');
      }
      for (let i = 0; i < 16; i++) {
        const x = i * 65 + random(45);
        rect(x - 45, 365 + random(65), 90, 200, '#34375f');
        if (i % 3 === 0) tower(x, 310 + random(57), 32 + random(23), 210, '#34375f');
      }
      for (let i = 0; i < 60; i++) {
        const x = random(960),
          y = 377 + random(85),
          h = 20 + random(42);
        rect(x, y, 3, 120, '#1e2a4b');
        for (let j = 1; j < 5; j++)
          poly(
            '#1e2a4b',
            x - 5 * j,
            y + (h * j) / 4,
            x,
            y - h * 0.55 + (h * j) / 4,
            x + 5 * j,
            y + (h * j) / 4
          );
      }
      rect(0, 467, 960, 61, '#182745');
      for (let i = 0; i < 116; i++) rect(random(960), 469 + random(57), random(48), 2, '#58b1c256');
      // Edges of a tile read as walkable only when the cell above is empty.
      s.room.tiles.forEach((row, j) => {
        for (let i = 0; i < 20; i++) {
          if (row[i] !== '#') continue;
          const x = i * 48,
            y = 48 + j * 48;
          const edge = s.room.tiles[j - 1]?.[i] !== '#';
          rect(x, y, 48, 48, '#0c182d');
          rect(x + 1, y + 1, 46, 41, '#203758');
          rect(x + 3, y + 3, 42, 36, '#192b49');
          rect(x + 3, y + 27, 42, 2, '#12233d');
          rect(x + 12 + random(18), y + 29, 2, 10, '#12233d');
          if (edge) {
            rect(x, y, 48, 11, '#346786');
            rect(x, y, 48, 5, '#88dcda');
            for (let n = 0; n < 8; n++) {
              const a = x + n * 6;
              rect(a, y + 4, 6, random(10), '#4b9696');
              if (random(3) === 0) rect(a, y - 2, 3, 5, '#91ffe6');
            }
            if (j < 9 && random(2)) {
              const a = x + random(30) + 8,
                length = 9 + random(29);
              rect(a, y + 39, 2, length, '#183250');
              for (let k = 0; k < length; k += 8)
                rect(a + (k % 16 ? 2 : -5), y + 39 + k, 5, 5, '#4a9d99');
            }
          }
        }
      });
      c = ctx;
      cached = s.room;
    }
    return function render(s, input, paused) {
      if (cached !== s.room) landscape(s);
      c.drawImage(scene, 0, 0);
      const frame = reduced ? 0 : s.frame;
      for (let n = 0; n < 21; n++) {
        const x = (n * 153 + (project.seed % 111) + frame * 0.12) % 960,
          y = 220 + ((n * 77) % 230) + Math.sin(n + frame * 0.03) * 9;
        rect(x, y, 3, 3, '#ffe5a9b0');
      }
      for (const e of s.room.entities) {
        const x = e.x * 48,
          y = e.y * 48 + 48;
        if (e.kind === 'plate') {
          const active = s.room.rules.some((r) => r.source === e.id && s.open.has(r.door));
          const color = active ? '#70ffc3' : '#ffbf47';
          halo(x + 24, y + 43, 35, color);
          rect(x + 1, y + 40, 46, 8, '#502b34');
          rect(x + 4, y + (active ? 42 : 37), 40, 5, color);
          rect(x + 9, y + 38, 30, 2, '#fff2bb');
          if (!active) {
            const f = Math.sin(frame * 0.077) * 4;
            poly(color, x + 13, y + 16 + f, x + 35, y + 16 + f, x + 24, y + 27 + f);
          }
        }
        if (e.kind === 'door') {
          const until = s.open.get(e.id);
          if (!until) {
            rect(x + 2, y, 44, 48, '#331c39');
            for (let i = 0; i < 4; i++) {
              rect(x + 4 + 11 * i, y, 7, 48, '#cb6046');
              rect(x + 4 + 11 * i, y, 2, 48, '#ffbc5c');
            }
            rect(x, y + 17, 48, 14, '#852e35');
            rect(x + 15, y + 14, 18, 20, '#ffca58');
            disc(x + 24, y + 22, 4, '#391f35');
            rect(x + 22, y + 24, 4, 6, '#391f35');
          } else {
            rect(x, y, 48, 5, '#73ffd1');
            rect(x, y + 45, 48, 3, '#73ffd1');
            if (Number.isFinite(until))
              text(
                Math.ceil((until - s.tick) / 60) + 's',
                x + 24,
                y + 23,
                19,
                '#fff',
                'center',
                46
              );
          }
        }
        if (e.kind === 'lantern' && !s.collected.has(e.id)) {
          const dy = 5 + Math.sin(frame / 18 + e.x) * 3;
          halo(x + 24, y + dy + 19, 42, '#ffb238');
          sprite(lantern, x + 11, y + dy);
        }
        if (e.kind === 'exit') {
          halo(x + 24, y + 26, 66, '#6ffecf');
          disc(x + 24, y + 20, 22, '#9affce');
          rect(x + 2, y + 20, 44, 28, '#9affce');
          disc(x + 24, y + 20, 17, '#176766');
          rect(x + 7, y + 20, 34, 28, '#176766');
          const dx = Math.sin(frame / 12) * 3;
          rect(x + 13 + dx, y + 23, 14, 5, '#fffad7');
          poly('#fffad7', x + 24 + dx, y + 15, x + 35 + dx, y + 25, x + 24 + dx, y + 36);
        }
        if (e.kind === 'checkpoint') {
          const color = s.checkpoint === e ? '#63fbd7' : '#ff9aa6';
          rect(x + 9, y + 3, 4, 45, '#ffebd2');
          disc(x + 11, y + 3, 3, '#fff9d4');
          poly(color, x + 13, y + 6, x + 42, y + 6, x + 35, y + 16, x + 42, y + 26, x + 13, y + 26);
          rect(x + 19, y + 14, 10, 4, '#fff');
          rect(x + 22, y + 11, 4, 10, '#fff');
        }
        if (e.kind === 'platform') {
          for (let i = 0; i < 12; i++) {
            rect(x + 24 + (e.to.x - e.x) * 4 * i, y + (e.to.y - e.y) * 4 * i, 3, 3, '#d7faffcc');
          }
        }
      }
      for (const p of s.platforms) {
        const x = p.x / 2,
          y = p.y / 2 + 48;
        rect(x, y, 48, 13, '#285389');
        rect(x, y, 48, 5, '#d5ffff');
        rect(x + 7, y + 13, 34, 5, '#1f3562');
        for (let i = 0; i < 3; i++) rect(x + 11 + i * 10, y + 9, 6, 6, '#8ee5ff');
      }
      c.save();
      c.translate(Math.round(s.x / 2), Math.round(s.y / 2) + 48);
      c.scale(s.facing, 1);
      const bob = s.moving && !s.vy ? (Math.floor(frame / 6) % 2) * 2 : 0;
      sprite(courier, -21, -39 - bob);
      c.restore();
      // HUD above the world, controls along the bottom edge.
      rect(0, 0, 960, 48, '#0b152a');
      const hint = s.timed ? project.challenge.objective : s.room.hint;
      text(s.room.name, 18, 23, 20, '#fff5d6', 'left', 185);
      text(hint, 218, 24, 17, '#d7ebff', 'left', 535);
      sprite(lantern, 770, 11, 2);
      text(
        s.collected.size + '/' + s.room.entities.filter((e) => e.kind === 'lantern').length,
        795,
        24,
        19,
        '#ffda78'
      );
      text(
        s.timed ? Math.ceil(s.remaining / 60) + ' s' : '♥ '.repeat(3 - s.deaths),
        940,
        24,
        20,
        s.timed ? '#89ffe9' : '#ffa2a6',
        'right',
        88
      );
      const key = (x, w, bit, label) => {
        rect(x, 482, w, 44, input & bit ? '#187461' : '#07152de6');
        rect(x, 524, w, 2, '#9fe9ea');
        text(label, x + w / 2, 505, 20, '#e9ffff', 'center');
      };
      key(4, 96, 1, '←');
      key(106, 96, 2, '→');
      key(803, 153, 4, 'Jump ↑');
      text(
        '← →   Move     ·     Space   Jump' + (s.timed ? '' : '     ·     R   Retry'),
        500,
        504,
        16,
        '#f6ffff',
        'center'
      );
      if (paused || s.status !== 'playing') {
        rect(0, 0, 960, 528, '#071629bc');
        const playing = s.status === 'playing';
        text(
          playing
            ? 'Paused'
            : s.status === 'won'
              ? 'Trail complete!'
              : s.remaining === 0 && s.timed
                ? 'Time’s up'
                : 'Lost the trail',
          480,
          236,
          44,
          '#fff5cc',
          'center'
        );
        text(
          playing
            ? hint
            : s.score + ' points' + (s.timed ? '' : '   ·   Tap or press R to play again'),
          480,
          294,
          21,
          '#d0fff3',
          'center',
          820
        );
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
      ArrowUp: 4,
      KeyW: 4,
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
      const hz = { jump: 190, light: 720, flag: 475, open: 315, fall: 165, won: 560, lost: 118 }[
        name
      ];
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
        ...(timed ? {} : { progress, level: options.level, spawn: options.spawn, onSave: options.onSave }),
      });
    let game = fresh(timed ? undefined : options.progress);
    const paint = renderer(
      canvas,
      project,
      options.reducedMotion || globalThis.matchMedia?.('(prefers-reduced-motion: reduce)').matches
    );
    const mask = () => [...keys.values(), ...touches.values()].reduce((a, b) => a | b, 0);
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
      game = fresh(undefined);
      reset();
    }
    function listen(target, event, fn) {
      target.addEventListener(event, fn, { signal: listeners.signal });
    }
    canvas.tabIndex = 0;
    canvas.style.touchAction = 'none';
    canvas.setAttribute(
      'aria-label',
      'Lantern Run. Move with arrow keys. Jump with Space.' + (timed ? '' : ' Restart with R.')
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
      return x < 0 || x > 960 || y < 0 || y > 528 ? 0 : x < 104 ? 1 : x < 480 ? 2 : 4;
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
      pulse |= bit;
    });
    listen(canvas, 'pointermove', (e) => {
      if (touches.has(e.pointerId)) touches.set(e.pointerId, point(e));
    });
    for (const name of ['pointercancel', 'lostpointercapture', 'pointerup']) {
      listen(canvas, name, (e) => touches.delete(e.pointerId));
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
