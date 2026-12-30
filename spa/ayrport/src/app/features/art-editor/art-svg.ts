import { type Artwork, type Keyframe, type Layer, check, stops, validate } from './art-project';

export function vectorIssue(doc: Artwork): string {
  const layers = doc.layers.filter((l) => !l.hidden);
  if (!layers.length) return 'Add a visible layer.';
  const issues = [];
  if (layers.some((l) => l.content.kind === 'image')) issues.push('pictures');
  if (layers.some((l) => l.content.kind === 'text')) issues.push('editable text');
  if (layers.some((l) => l.mask !== 'none')) issues.push('masks');
  return issues.length
    ? 'SVG cannot include ' + issues.join(', ') + '. Hide these layers or choose PNG.'
    : '';
}

/** Build the VectorGraphic.cs dialect from validated numbers, hex paints and internal IDs only.
 * At most 64 layers × (two transforms, one opacity animation, one two-stop gradient,
 * one shape, 512 point pairs). This also bounds element count, path length and depth.
 */
export function vector(doc: Artwork): string {
  validate(doc);
  const issue = vectorIssue(doc);
  check(!issue, issue);
  const defs: string[] = [];
  const layers = doc.layers
    .filter((l) => !l.hidden)
    .map((l, i) => {
      if (l.gradient) {
        defs.push(
          `<linearGradient id="g${i}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${l.fill}" /><stop offset="1" stop-color="${l.gradient}" /></linearGradient>`
        );
      }
      const frames = stops(l);
      const translate = ({ x, y }: Keyframe) => `${x + l.width / 2} ${y + l.height / 2}`;
      function animate(
        type: 'translate' | 'rotate' | 'opacity',
        value: (k: Keyframe) => string | number
      ) {
        const values = frames.map(value);
        if (values.every((v) => v === values[0])) return '';
        const tag =
          type === 'opacity'
            ? 'animate attributeName="opacity"'
            : `animateTransform attributeName="transform" type="${type}"`;
        return `<${tag} values="${values.join(';')}" keyTimes="${frames.map((k) => k.at / 1000).join(';')}" dur="${doc.duration}s" repeatCount="indefinite" />`;
      }
      return (
        `<g transform="translate(${translate(frames[0])})" opacity="${l.opacity}">` +
        animate('translate', translate) +
        animate('opacity', (k) => k.opacity) +
        `<g transform="rotate(${l.rotation})">` +
        animate('rotate', (k) => k.rotation) +
        shape(l, l.gradient ? `url(#g${i})` : l.fill) +
        '</g></g>'
      );
    });
  const xml =
    `<svg xmlns="http://www.w3.org/2000/svg" width="${doc.width}" height="${doc.height}" viewBox="0 0 ${doc.width} ${doc.height}">` +
    (defs.length ? '<defs>' + defs.join('') + '</defs>' : '') +
    layers.join('') +
    '</svg>';
  check(xml.length <= 512 * 1024, 'The SVG exceeds 512 KiB. Simplify paths or choose PNG.');
  return xml;
}

function shape({ width, height, content }: Layer, paint: string) {
  const x = -width / 2,
    y = -height / 2;
  if (content.kind === 'rectangle')
    return `<rect x="${x}" y="${y}" width="${width}" height="${height}" fill="${paint}" />`;
  if (content.kind === 'ellipse')
    return `<ellipse cx="0" cy="0" rx="${-x}" ry="${-y}" fill="${paint}" />`;
  check(content.kind === 'path');
  const points = content.points.map((p) => `${x + p.x * width} ${y + p.y * height}`).join(' L');
  return content.closed
    ? `<path d="M${points} Z" fill="${paint}" />`
    : `<path d="M${points}" fill="none" stroke="${paint}" stroke-width="${content.line}" stroke-linejoin="round" stroke-linecap="round" />`;
}
