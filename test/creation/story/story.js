const key = 'ayrport.research.last-light.v1';
const byId = id => document.getElementById(id);
const scene = byId('scene');
const words = byId('words');
const use = byId('use');
const headings = ['The lantern room', 'Rescue', 'Morning'];
const example = [
  'Three flashes beyond the rocks. A boat was trying to reach me, and I had enough oil for one last light.',
  'I lit the lamp. A small boat nosed into the cove. My sister waved from the bow, holding a fresh can of oil.',
  'At dawn I saw the boat resting safely on the sand. In the wet sand beside it, someone had written my name.',
];

let draft;
let status = '';
try {
  const saved = JSON.parse(sessionStorage.getItem(key));
  if (Array.isArray(saved?.texts) && saved.texts.length === example.length &&
      saved.texts.every(text => typeof text === 'string' && text.length <= words.maxLength) &&
      Number.isInteger(saved.selected) && saved.selected >= 0 && saved.selected < example.length) {
    draft = saved;
    status = 'Saved in this tab';
  }
} catch {
  // An unavailable or invalid session must still allow a fresh trial.
}

function show(panel, focus) {
  for (const section of document.querySelectorAll('section')) {
    section.hidden = section.id !== panel;
  }
  focus.focus();
}

function updateStatus() {
  const missing = draft.texts.findIndex(text => !text.trim());
  byId('preview').disabled = missing !== -1;
  byId('status').textContent = missing === -1
    ? status
    : status + ' · Add text to “' + headings[missing] + '” to preview.';
}

function save() {
  try {
    sessionStorage.setItem(key, JSON.stringify(draft));
    status = 'Saved in this tab';
  } catch {
    status = 'Unable to save. Reloading will lose changes.';
  }
  updateStatus();
}

function home() {
  byId('excerpt').textContent = draft?.texts[0] ?? example[0];
  use.textContent = draft ? 'Continue editing' : 'Use this story';
}

function edit() {
  scene.selectedIndex = draft.selected;
  words.value = draft.texts[draft.selected];
  updateStatus();
  show('editor', words);
}

function read(index) {
  byId('heading').textContent = headings[index];
  byId('passage').textContent = draft.texts[index];
  byId('choices').hidden = index !== 0;
  byId('restart').hidden = index === 0;
  show('reader', byId('heading'));
}

use.onclick = () => {
  if (!draft) {
    draft = { texts: [...example], selected: 0 };
    save();
  }
  edit();
};
scene.onchange = () => {
  draft.selected = scene.selectedIndex;
  words.value = draft.texts[draft.selected];
  save();
};
words.oninput = () => {
  draft.texts[draft.selected] = words.value;
  save();
};
byId('preview').onclick = byId('restart').onclick = () => read(0);
byId('signal').onclick = () => read(1);
byId('wait').onclick = () => read(2);
byId('edit').onclick = edit;
byId('leave').onclick = () => {
  home();
  show('start', use);
};
home();
