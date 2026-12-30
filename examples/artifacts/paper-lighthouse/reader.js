// Add individual recordings as files. Copy the exact spoken paragraph into
// "text" when recording. An edit to that paragraph retires only its own take.
const takes = {
  // post: { file: 'opening.ogg', text: 'On the last day of the flood, I found a letter from my sister wedged under the kitchen door.' },
};

const chapters = Array.from(document.querySelectorAll('section'));
const chapter = document.querySelector('#chapter');
const paragraph = document.querySelector('#paragraph');
const player = document.querySelector('audio');
const notice = document.querySelector('footer div');
const first = document.querySelector('p');
const key = 'paper-lighthouse.position.v1';
const find = id => Array.from(document.querySelectorAll('p')).find(p => p.id === id);

for (const section of chapters) {
  chapter.add(new Option(section.querySelector('h2').textContent, section.querySelector('p').id));
}
for (const link of document.querySelectorAll('section a')) {
  if (!find(link.hash.slice(1))) {
    link.replaceWith('Missing destination for “' + link.textContent + '”. Check the paragraph ID.');
  }
}

function show(id, focus) {
  const current = find(id) || first;
  const active = current.closest('section');
  chapters.forEach(section => { section.hidden = section !== active; });
  chapter.selectedIndex = chapters.indexOf(active);
  paragraph.replaceChildren();
  active.querySelectorAll('p').forEach((p, i) => {
    paragraph.add(new Option(i + 1, p.id));
    p.tabIndex = -1;
    if (p === current) p.setAttribute('aria-current', 'location');
    else p.removeAttribute('aria-current');
  });
  paragraph.value = current.id;
  if (focus) current.focus();

  let message;
  try {
    localStorage.setItem(key, current.id);
    message = 'Place marked for this visit.';
  } catch {
    message = 'Your place lasts until you leave this page.';
  }
  player.pause();
  player.removeAttribute('src');
  player.hidden = true;
  const take = Object.hasOwn(takes, current.id) && takes[current.id];
  if (take && take.text !== current.textContent) {
    message += ' Text changed. Record a new take for this paragraph.';
  } else if (take && /^[a-z0-9_-]+\.(ogg|mp3|wav|m4a)$/i.test(take.file)) {
    player.src = take.file;
    player.hidden = false;
  }
  player.load();
  notice.textContent = message;
}

let saved;
try { saved = localStorage.getItem(key); } catch { /* Storage can be disabled. */ }
show(location.hash.slice(1) || saved, false);
window.onhashchange = () => show(location.hash.slice(1), true);
chapter.onchange = paragraph.onchange = event => { location.hash = event.target.value; };
document.onvisibilitychange = () => { if (document.hidden) player.pause(); };
