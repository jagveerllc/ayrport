// Rocket Run: the rocket, the round and what is kept of it. services.js has the scoreboard and the room.
import { connect } from './ayrport.js';
import { services } from './services.js';

const find = (selector) => document.querySelector(selector);
const rocket = find('#rocket');

// ?preview=quick-catch is the short challenge: the same rocket, three catches, 20 seconds.
const preview = new URLSearchParams(location.search).get('preview');
const player = await connect({ preview });
const target = preview ? 3 : 10;

/** What is kept: the rockets of this round, and those of all rounds together. */
const progress = { caught: 0, total: 0 };
let panel = null;

function show() {
  const done = progress.caught === target;
  rocket.disabled = done;
  find('#score').textContent = done
    ? `Mission complete! ${preview ? 'Three' : 'Ten'} rockets caught.`
    : `Caught: ${progress.caught} / ${target}`;
}

function move(left = 10 + Math.random() * 80, top = 15 + Math.random() * 70) {
  rocket.style.left = `${left}%`;
  rocket.style.top = `${top}%`;
}

/** Goes on from what was saved, unless this window has caught more. False then. */
async function load() {
  const data = (await player.saves.load('main'))?.data;
  // Another version of the game can have written the save, so each value is checked.
  if (!Number.isInteger(data?.total) || data.total < progress.total) return false;
  progress.total = data.total;
  if (Number.isInteger(data.caught) && data.caught >= 0 && data.caught <= target)
    progress.caught = data.caught;
  show();
  return true;
}

/** Saves after each catch and not only at the end: a tab can close at any moment. */
async function save() {
  try {
    await player.saves.save('main', progress);
    panel.say('Your progress is saved.');
  } catch (error) {
    if (error.code !== 'conflict') return panel.fail(error);
    // Another window has saved too. The one with more rockets counts.
    const other = await load().catch(() => null);
    if (other === false) return save();
    panel.say('You also play in another window. This one goes on from there.');
  }
}

rocket.addEventListener('click', () => {
  progress.caught += 1;
  progress.total += 1;
  move();
  show();
  const done = progress.caught === target;
  if (done) player.finished('won');
  if (preview) return;
  save();
  panel.caught(progress);
  if (!done) return;
  find('#restart').focus();
  player.achievements.unlock('all-ten').catch(panel.fail);
});

if (preview) {
  for (const part of document.querySelectorAll('section, #restart')) part.remove();
  let left = 20;
  // `animate` stands still while the player is paused, and so does the clock.
  const end = player.animate((seconds) => {
    left -= seconds;
    find('#goal').textContent = `Catch three rockets. ${Math.max(0, Math.ceil(left))} seconds left.`;
    if (left > 0 && progress.caught < target) return;
    end();
    if (progress.caught < target) player.finished('lost');
    rocket.disabled = true;
  });
} else {
  panel = services(player, progress);
  find('#restart').addEventListener('click', () => {
    progress.caught = 0;
    move(50, 50);
    show();
    save();
    rocket.focus();
  });
  // A player that answers late has another save than the browser.
  player.on('welcome', () => load().catch(panel.fail));
  await load().then(panel.ready, panel.fail);
}
show();
player.ready();
