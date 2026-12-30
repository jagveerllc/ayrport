const key = 'tide-lines.stanza.v1';
const links = Array.from(document.querySelectorAll('nav a'));
const statusLine = document.querySelector('small');

function mark(hash) {
  const selected = links.find(link => link.hash === hash) || links[0];
  for (const link of links) {
    const stanza = document.getElementById(link.hash.slice(1));
    if (!stanza) continue;
    stanza.toggleAttribute('data-mark', link === selected);
    if (link === selected) link.setAttribute('aria-current', 'location');
    else link.removeAttribute('aria-current');
  }
  try {
    localStorage.setItem(key, selected.hash);
    statusLine.textContent = 'Stanza marked for this visit.';
  } catch {
    statusLine.textContent = 'Stanza marked for this visit.';
  }
}

let saved;
try { saved = localStorage.getItem(key); } catch { /* Links still work without storage. */ }
mark(location.hash || saved);
window.onhashchange = () => mark(location.hash);
