// Edit the cue times and captions together. Keep times strictly increasing.
const cues = [
  { at: 0, name: 'Departure', text: 'A last look at home.' },
  { at: 3, name: 'High pass', text: 'The sun fills the windows.' },
  { at: 6, name: 'Slingshot', text: 'The moon swings into view.' },
  { at: 9, name: 'Return', text: 'The long way back.' },
];

const get = id => document.getElementById(id);
const scrub = get('position');
const play = get('play');
const duration = Number(scrub.max);
let active = -1;
let time = 0;
let playing = false;
let start = 0;
let frame;

const chapters = cues.map(({ at, name }) => {
  const button = document.createElement('button');
  button.textContent = name;
  button.addEventListener('click', () => seek(at));
  get('cues').append(button);
  return button;
});

function draw(seconds) {
  time = Math.min(seconds, duration);
  const angle = Math.PI * (1 + 2 * time / duration);
  const x = 308 * Math.cos(angle);
  const y = 145 * Math.sin(angle);
  const heading = Math.atan2(145 * Math.cos(angle), -308 * Math.sin(angle)) * 180 / Math.PI;
  get('probe').setAttribute('transform', 'rotate(-14 403 229) translate(' + (x + 403) + ' ' + (y + 229) + ') rotate(' + heading + ')');
  get('plume').setAttribute('transform', 'scale(' + (1 + .18 * Math.sin(time * 13)) + ' 1)');
  scrub.value = time;
  get('time').textContent = time.toFixed(1) + ' s';
  const index = cues.filter(cue => cue.at <= time).length - 1;
  if (active === index) return;
  active = index;
  get('chapter').textContent = cues[index].name;
  get('caption').textContent = cues[index].text;
  chapters.forEach((button, i) => button.setAttribute('aria-current', String(i === index)));
}

function stop() {
  playing = false;
  cancelAnimationFrame(frame);
  play.textContent = time >= duration ? 'Replay' : 'Play';
}

function tick(now) {
  draw(Math.max(0, (now - start) / 1000));
  if (time >= duration) stop();
  else frame = requestAnimationFrame(tick);
}

function seek(seconds) {
  draw(seconds);
  stop();
}

play.addEventListener('click', () => {
  if (playing) return stop();
  if (time >= duration) draw(0);
  playing = true;
  start = performance.now() - time * 1000;
  play.textContent = 'Pause';
  frame = requestAnimationFrame(tick);
});
scrub.addEventListener('input', () => seek(Number(scrub.value)));
document.addEventListener('visibilitychange', () => { if (document.hidden) stop(); });
window.addEventListener('pagehide', stop);
draw(0);
