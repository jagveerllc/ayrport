// The SVGs double as posters and thumbnails. Edit the named groups in each print.
const prints = [
  ['cove.svg', 'Kite cove', 'A pale sun over an indigo arch and two red sails.', 'The wind changes. Both boats turn for home.'],
  ['beacon.svg', 'The keeper', 'A striped lighthouse on a purple cliff casts a gold beam over dark waves.', 'One light for the reef. Two for the channel.'],
  ['sound.svg', 'The narrows', 'A tiny orange canoe crosses a mint inlet between steep pine forests.', 'Even the shadows smell of cedar.'],
];

const element = (id) => document.getElementById(id);
const thumbnails = prints.map(([path, title], i) => {
  const thumb = document.createElement('button');
  thumb.setAttribute('aria-label', title);
  const image = new Image();
  image.src = path;
  image.alt = '';
  thumb.append(image);
  thumb.addEventListener('click', () => show(i));
  element('strip').append(thumb);
  return thumb;
});

let index = 0;
const digits = n => String(n).padStart(2, '0');
function show(i) {
  index = (i + prints.length) % prints.length;
  const [path, name, alt, description] = prints[index];
  element('print').src = path;
  element('print').alt = alt;
  element('name').textContent = name;
  element('number').textContent = digits(index + 1) + ' / ' + digits(prints.length);
  element('description').textContent = description;
  thumbnails.forEach((button, n) => button.setAttribute('aria-current', String(n === index)));
}

element('previous').addEventListener('click', () => show(index - 1));
element('next').addEventListener('click', () => show(index + 1));
document.addEventListener('keydown', (event) => {
  if (event.altKey || event.metaKey || event.ctrlKey) return;
  if (!['ArrowLeft', 'ArrowRight'].includes(event.key)) return;
  event.preventDefault();
  show(index + (event.key === 'ArrowLeft' ? -1 : 1));
  thumbnails[index].focus();
});
show(0);
