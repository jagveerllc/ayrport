const element = id => document.getElementById(id);
const reduced = matchMedia('(prefers-reduced-motion: reduce)');
const bars = [element('first'), element('second')];
const steps = [];
let context;
let player;
let recording;
let frame;
let position = -1;
let generation = 0;

for (let i = 0; i < 16; i++) {
  const petal = document.createElementNS('http://www.w3.org/2000/svg', 'ellipse');
  petal.setAttribute('fill', i % 2 ? '#f7ba9c' : '#9bdebf');
  petal.setAttribute('cy', '-56');
  petal.setAttribute('rx', '13');
  petal.setAttribute('ry', String(34 + (i * 7) % 18));
  petal.setAttribute('transform', 'rotate(' + i * 22.5 + ')');
  element('flower').append(petal);
  steps.push({ petal, buttons: [] });
}
for (const track of tracks) {
  const title = document.createElement('h2');
  title.textContent = track.title;
  const row = document.createElement('div');
  row.className = 'seeds';
  row.id = track.id;
  element('tracks').append(title, row);
  track.notes.forEach((_, i) => {
    const button = document.createElement('button');
    const lock = bars[Math.floor(i / 8)];
    function show() {
      const index = track.notes[i];
      const pitch = track.pitches[index - 1];
      button.disabled = lock.checked;
      button.classList.toggle('note', !!index);
      button.textContent = pitch || '·';
      button.setAttribute('aria-label', [track.title, 'step ' + (i + 1), pitch || 'rest'].join(', '));
    }
    lock.addEventListener('change', show);
    button.onclick = () => {
      track.notes[i] = (track.notes[i] + 1) % (track.pitches.length + 1);
      show();
    };
    show();
    steps[i].buttons.push(button);
    row.append(button);
  });
}

function highlight(index) {
  if (index === position) return;
  position = index;
  element('position').textContent = String(index + 1).padStart(2, '0') + ' / 16';
  steps.forEach(({ petal, buttons }, i) => {
    const active = i === index;
    petal.setAttribute('opacity', active ? '1' : '0.58');
    buttons.forEach(button => button.classList.toggle('current', active));
  });
}
function stop() {
  generation++;
  cancelAnimationFrame(frame);
  player?.stop();
  player?.disconnect();
  player = null;
  element('fields').disabled = false;
  element('play').textContent = 'Play loop';
  highlight(0);
}
highlight(0);
element('play').onclick = async () => {
  if (element('fields').disabled) return stop();
  const token = ++generation;
  element('fields').disabled = true;
  element('play').textContent = 'Stop';
  element('status').textContent = '';
  try {
    context ??= new AudioContext();
    await context.resume();
    const loop = await render('mix', recording);
    if (token !== generation) return;
    player = context.createBufferSource();
    player.buffer = loop;
    player.loop = true;
    player.connect(context.destination);
    const start = context.currentTime;
    player.start(start);
    function animate() {
      const time = context.currentTime - start;
      highlight(Math.floor(time / step) % 16);
      element('flower').setAttribute('transform', 'rotate(' + (reduced.matches ? 0 : time * 7) + ')');
      frame = requestAnimationFrame(animate);
    }
    animate();
  } catch {
    if (token !== generation) return;
    stop();
    element('status').textContent = 'This browser could not start Web Audio.';
  }
};
document.addEventListener('visibilitychange', () => { if (document.hidden) stop(); });
window.addEventListener('pagehide', stop);

async function withBusyFields(action) {
  element('fields').disabled = element('play').disabled = true;
  try {
    await action();
  } catch (error) {
    element('status').textContent = error.message;
  } finally {
    element('fields').disabled = element('play').disabled = false;
  }
}

element('clip').onchange = () => withBusyFields(async () => {
  const file = element('clip').files[0];
  element('clip').value = '';
  if (!file) return;
  if (file.size < 44 || file.size > 4 * 1024 * 1024)
    throw new Error('Choose a PCM WAV up to 4 MiB.');
  const bytes = await file.arrayBuffer();
  const header = new DataView(bytes);
  if (header.getUint32(0) !== 0x52494646 || header.getUint32(8) !== 0x57415645 ||
      header.getUint32(12) !== 0x666d7420 || header.getUint16(20, true) !== 1 ||
      ![1, 2].includes(header.getUint16(22, true)) || header.getUint16(34, true) !== 16 ||
      header.getUint32(24, true) < 8000 || header.getUint32(24, true) > 96000)
    throw new Error('Use a 16-bit mono or stereo PCM WAV at 8 to 96 kHz.');
  recording = await new OfflineAudioContext(1, frames, rate).decodeAudioData(bytes);
  element('clear').disabled = false;
  element('status').textContent = 'Added ' + file.name + ' as a recording.';
});
element('clear').onclick = () => {
  recording = null;
  element('clear').disabled = true;
  element('status').textContent = 'Recording removed.';
};
element('export').onclick = () => withBusyFields(async () => {
  const stem = element('stem').value;
  if (stem === 'clip' && !recording) throw new Error('Add a recording first.');
  const link = document.createElement('a');
  link.href = URL.createObjectURL(wav(await render(stem, recording)));
  link.download = 'pulse-garden-' + stem + '.wav';
  link.click();
  setTimeout(() => URL.revokeObjectURL(link.href), 30000);
  element('status').textContent = 'WAV rendered. If downloads are blocked, use a local browser.';
});
