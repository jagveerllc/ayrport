/** A cover for a work that has no picture yet: its title on a color. */
export async function plainCover(title: string, color: string): Promise<Blob> {
  const canvas = document.createElement('canvas');
  [canvas.width, canvas.height] = [1200, 675];
  const draw = canvas.getContext('2d');
  if (!draw) throw new Error('This browser draws no pictures.');
  const back = /^#[0-9a-f]{6}$/.test(color) ? color : '#3b4a8f';
  draw.fillStyle = back;
  draw.fillRect(0, 0, 1200, 675);
  const [red, green, blue] = [1, 3, 5].map((at) => parseInt(back.slice(at, at + 2), 16));
  draw.fillStyle = 0.299 * red + 0.587 * green + 0.114 * blue > 150 ? '#000' : '#fff';
  draw.textAlign = 'center';
  draw.textBaseline = 'middle';
  let size = 132;
  let lines: string[];
  do {
    draw.font = `700 ${(size -= 12)}px system-ui, sans-serif`;
    lines = [''];
    for (const word of title.split(/\s+/)) {
      const longer = `${lines[lines.length - 1]} ${word}`.trim();
      if (draw.measureText(longer).width <= 1040) lines[lines.length - 1] = longer;
      else lines.push(word);
    }
  } while (size > 36 && lines.length * size * 1.15 > 520);
  lines.forEach((line, i) =>
    draw.fillText(line, 600, 337 + (i - (lines.length - 1) / 2) * size * 1.15, 1040)
  );
  return new Promise((resolve, reject) =>
    canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('No picture.'))), 'image/png')
  );
}
