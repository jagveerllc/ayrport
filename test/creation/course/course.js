import { draw, gates, fork, merge, finish } from './scene.js';

const byId = (id) => document.getElementById(id);
const panel = document.querySelector('section');
const progress = document.querySelector('progress');
const canvas = document.querySelector('canvas');
const pause = byId('pause');
const go = byId('go');
const reset = byId('reset');
const metrics = byId('metrics');
const keys = new Set();
let z = 0,
  x = 0,
  diamonds = 0,
  time = 0,
  target = 0,
  route = 0;
let frame,
  pointer,
  last,
  running = false,
  checkpoint = null;
let samples = [],
  cancels = 0,
  touches = 0;
let message = '',
  expires = 0;

function paint(bank = 0) {
  draw(z, x, bank);
  progress.value = z;
  byId('distance').textContent = Math.round(finish - z) + ' m to go · ' + time.toFixed(1) + ' s';
  byId('score').textContent = '◆ ' + diamonds + ' / 6';
  byId('notice').textContent = time < expires ? message : '';
  document.querySelector('i').style.left = 50 + (x / 4) * 50 + '%';
}

function announce(text, duration = 1) {
  message = text;
  expires = time + duration;
}

function stop(done) {
  cancelAnimationFrame(frame);
  running = false;
  keys.clear();
  pointer = undefined;
  panel.hidden = false;
  pause.hidden = byId('steer').hidden = true;
  reset.hidden = false;
  const won = diamonds >= 3;
  document.querySelector('h1').textContent = done ? (won ? 'Pass cleared' : 'Try again') : 'Paused';
  byId('hint').textContent = done
    ? diamonds +
      ' of 6 diamonds · ' +
      time.toFixed(2) +
      ' s · ' +
      (route < 0 ? 'Shortcut' : 'Long route')
    : 'Catch 3 diamonds to win. Go left at the fork for a boost.';
  go.textContent = done ? 'Retry checkpoint' : 'Resume';
  go.onclick = done ? () => start(checkpoint) : () => start();
  // The cross-origin smoke harness can receive a single non-sensitive result.
  // No inbound commands, storage, identity or platform bridge.
  if (done && window.parent !== window && document.referrer && /^#[a-f0-9]{32}$/.test(location.hash)) {
    const parent = new URL(document.referrer);
    if (parent.hostname === '127.0.0.1' && location.hostname === '127.0.0.1') {
      window.parent.postMessage({ event: 'finish', won, nonce: location.hash.slice(1) }, parent.origin);
    }
  }
  if (samples.length) {
    metrics.hidden = false;
    const sorted = samples.slice().sort((a, b) => a - b);
    const p95 = sorted[Math.ceil(sorted.length * 0.95) - 1];
    const fast = sorted.filter((ms) => ms <= 1000 / 30).length;
    metrics.textContent =
      sorted.length +
      ' frames · p95 ' +
      p95.toFixed(1) +
      ' ms · ' +
      ((100 * fast) / sorted.length).toFixed(1) +
      '% at 30+ fps · ' +
      touches +
      ' touches · ' +
      cancels +
      ' cancelled';
  }
}

function start(from) {
  if (running) return;
  if (from) {
    ({ z, x, diamonds, time, route } = from);
    if (!z) checkpoint = null;
    expires = 0;
  }
  target = x;
  last = undefined;
  running = panel.hidden = true;
  pause.hidden = byId('steer').hidden = false;
  paint();
  frame = requestAnimationFrame(tick);
}

function tick(now) {
  if (!running) return;
  const ms = last === undefined ? 0 : now - last;
  if (ms > 0) samples.push(ms);
  last = now;
  const dt = Math.min(ms / 1000, 0.1);
  time += dt;
  const previous = z;
  z = Math.min(finish, z + dt * (route < 0 && previous < merge ? 35 : 20));
  const right = keys.has('ArrowRight') || keys.has('KeyD');
  const left = keys.has('ArrowLeft') || keys.has('KeyA');
  if (left || right) target = Math.min(4, Math.max(-4, x + dt * 9 * (right - left)));
  const before = x;
  x += Math.min(dt * 12, Math.max(-dt * 12, target - x));
  if (previous < 112 && z >= 112) announce('← Left fork boosts speed', 2);
  if (previous < fork && z >= fork) {
    route = x < 0 ? -1 : 1;
    announce(route < 0 ? 'Shortcut!' : 'Long route');
  }
  if (z >= fork && z < merge) x = route * Math.max(0.4, route * x);
  if (previous < merge && z >= merge) {
    checkpoint = { z, x, diamonds, time, route };
    announce('Checkpoint');
  }
  for (const [depth, offset] of gates) {
    if (previous < depth && z >= depth) {
      if (Math.abs(x - offset) <= 1.6) {
        diamonds++;
        announce('◆ +1');
      } else announce('Missed');
    }
  }
  paint(Math.max(-0.22, Math.min(0.22, (before - x) * 0.9)));
  if (z === finish) stop(true);
  else frame = requestAnimationFrame(tick);
}

const restart = () => start({ z: 0, x: 0, diamonds: 0, time: 0, route: 0 });
pause.onclick = () => stop(false);
go.onclick = reset.onclick = restart;
document.addEventListener('visibilitychange', () => {
  if (document.hidden && running) stop(false);
});
window.addEventListener('resize', () => paint());
window.addEventListener('keydown', (event) => {
  if (!running) return;
  if (event.code === 'Escape') stop(false);
  else keys.add(event.code);
});
window.addEventListener('keyup', (event) => keys.delete(event.code));
window.addEventListener('blur', () => keys.clear());
function steer(event) {
  if (pointer === event.pointerId)
    target = Math.min(4, Math.max(-4, ((event.clientX / innerWidth - 0.5) * 8) / 0.68));
}
canvas.onpointerdown = (event) => {
  if (!running || pointer !== undefined) return;
  if (event.pointerType === 'touch') touches++;
  pointer = event.pointerId;
  canvas.setPointerCapture(pointer);
  steer(event);
};
canvas.onpointermove = steer;
canvas.onpointercancel = canvas.onpointerup = (event) => {
  if (pointer !== event.pointerId) return;
  if (event.type === 'pointercancel' && event.pointerType === 'touch') cancels++;
  pointer = undefined;
  if (event.type === 'pointercancel') target = x;
};
paint();
