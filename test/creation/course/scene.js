// Disposable course geometry in metres. Positive Z points down the course.
export const finish = 420;
export const gates = [
  [32, 0],
  [88, 2.6],
  [136, -2.6],
  [252, 2.5],
  [316, -2.6],
  [384, 2.6],
];
export const fork = 160;
export const merge = 224;
const center = (z) => 4 * Math.sin(z / 31) - 2 * Math.sin(z / 19);
const height = (z) => -0.09 * z + 0.8 * Math.sin(z / 22);
const split = (z) =>
  z < fork || z > merge ? 0 : 5 * Math.sin((Math.PI * (z - fork)) / (merge - fork)) ** 2;
const hash = (x) => Math.abs(Math.sin(x * 45.87 + 1) * 111.33) % 1;
const ctx = document.querySelector('canvas').getContext('2d', { alpha: false });
let w, h, focal, camX, camY, camZ;

function polygon(color, ...points) {
  ctx.beginPath();
  for (const [x, y] of points) ctx.lineTo(x, y);
  ctx.closePath();
  ctx.fillStyle = color;
  ctx.fill();
}

// Camera follows the slope. Draw the mesh strips back to front.
function project(x, y, z) {
  const depth = z - camZ;
  const size = focal / depth;
  return [w / 2 + (x - camX) * size, h * 0.34 + (camY - y - depth * 0.09) * size];
}

function sky(z) {
  const gradient = ctx.createLinearGradient(0, 0, 0, h * 0.4);
  for (const [t, color] of [
    [0, '#392655'],
    [0.44, '#cd5264'],
    [0.82, '#ffad61'],
    [1, '#ffedaf'],
  ]) {
    gradient.addColorStop(t, color);
  }
  ctx.fillStyle = gradient;
  ctx.fillRect(0, 0, w, h);
  ctx.fillStyle = '#fff0aa';
  ctx.beginPath();
  ctx.arc(w * 0.53, h * 0.257, Math.min(w * 0.15, h * 0.09), 0, 2 * Math.PI);
  ctx.fill();
  for (let j = 0; j < 3; j++) {
    const step = h * 0.085;
    const points = [[0, h]];
    for (let i = -1; i < w / step + 2; i++) {
      const x = i * step - center(z) * j * 1.2;
      const y = h * (0.302 + j * 0.027 - hash(i + j * 42) * 0.058);
      points.push(
        [x, y + 0.044 * h],
        [x + 0.24 * step, y],
        [x + 0.7 * step, y],
        [x + step, y + 0.038 * h],
      );
    }
    polygon(['#e98265', '#bd5760', '#763c61'][j], ...points, [w, h]);
  }
}

function strip(z) {
  const row =
    (depth, side, offset = 0) =>
    (x, y = 0) =>
      project(center(depth) + side * (x + offset), height(depth) + y, depth);
  const a = row(z, 1),
    b = row(z + 4, 1);
  polygon('#dc704b', a(-30), a(30), b(30), b(-30));
  for (const side of [-1, 1]) {
    const near = row(z, side, split(z)),
      far = row(z + 4, side, split(z + 4));
    const edge = (color, from, to) => polygon(color, near(from), near(to), far(to), far(from));
    edge('#453046', 0, 4.65);
    edge('#53374c', 3.8, 4.47);
    edge(z % 8 ? '#ff9658' : '#ffdf9a', 4.47, 4.65);
    if (z % 12 === 0) edge('#c48676', 0, 0.062);
    if (z >= fork && z < merge && side === -1) {
      polygon('#70f3d4', near(1.1), far(2.25), far(2.6), near(3.75), near(3), far(2.4), near(1.85));
    }
    // Stepped sandstone cliffs, with an occasional open view of the mesas.
    const cliff = (depth) => {
      const p = row(depth, side);
      const id = Math.floor((depth + side * 20) / 28);
      const d = 8 + split(depth) + hash(depth * side) * 3 + hash(id) * 7;
      const top = 3 + hash(id * side + 6) ** 2 * 24 + hash(depth) * 1.2;
      return [
        p(d - 1, -0.1),
        p(d + 1, top * 0.19),
        p(d + 1.3, top * 0.25),
        p(d + 3, top * 0.84),
        p(d + 3.4, top * 0.92),
        p(d + 4, top),
      ];
    };
    const l = cliff(z),
      r = cliff(z + 4);
    const strata =
      side === 1
        ? ['#a43840', '#cc4d36', '#b33d35', '#d55b39', '#ed7744']
        : ['#682d46', '#a54042', '#803446', '#ac4541', '#c85a42'];
    for (let j = 0; j < 5; j++) {
      polygon(strata[j], l[j], r[j], r[j + 1], l[j + 1]);
      if (hash(side * z) > 0.57) polygon('#43163536', l[j], r[j], r[j + 1]);
    }
    if (hash(z * side) > 0.68) {
      // Branched silhouettes along the shoulder.
      const cactus = (x, y) => near(6 + x, y);
      polygon(
        '#38233c',
        ...[
          [-0.14, 0],
          [-0.14, 0.8],
          [-0.59, 0.94],
          [-0.59, 1.6],
          [-0.43, 1.6],
          [-0.4, 1.1],
          [-0.14, 1.07],
          [-0.14, 2.3],
          [0.14, 2.3],
          [0.14, 1.43],
          [0.39, 1.52],
          [0.39, 1.94],
          [0.57, 1.94],
          [0.57, 1.34],
          [0.14, 1.18],
          [0.14, 0],
        ].map(([x, y]) => cactus(x, y)),
      );
    }
  }
  if (z === finish) {
    for (let i = -8; i < 8; i++) {
      for (let j = 0; j < 2; j++) {
        const check = (x, k) => project(center(z) + x * 0.56, height(z), z + k * 0.56);
        polygon(
          (i + j) % 2 ? '#fff1c0' : '#241631',
          check(i, j),
          check(i + 1, j),
          check(i + 1, j + 1),
          check(i, j + 1),
        );
      }
    }
  }
  const gate = gates.find(([depth]) => depth === z);
  if (!gate) return;
  const p = (x, y) => a(gate[1] + x, y);
  for (const side of [-1, 1]) {
    polygon('#76ffe0', p(side * 1.6, 0), p(side * 1.79, 0), p(side * 1.79, 2.7), p(side * 1.6, 2.5));
    polygon('#fff3b8', p(side * 1.6, 2.5), p(side * 1.79, 2.7), p(side * 0.93, 2.7));
  }
  polygon('#ffb143', p(0, 0.44), p(-0.57, 1.27), p(0, 2.1), p(0.57, 1.27));
  polygon('#fff7aa', p(0, 0.44), p(-0.57, 1.27), p(0, 2.1));
}

function glider(x, z, bank) {
  const p = (dx, y, dz) => project(x + dx, height(z + dz) + y + bank * dx, z + dz);
  polygon('#1b112caa', p(-1.2, 0, -0.4), p(-0.5, 0, 1.15), p(0.5, 0, 1.15), p(1.2, 0, -0.4));
  for (const side of [-1, 1]) {
    const v = (dx, y, dz) => p(side * dx, y, dz);
    polygon('#ff8b40', v(0, 0.48, 1.8), v(1.24, 0.66, -0.69), v(0.21, 0.44, -0.8));
    polygon('#ffe5ab', v(0.34, 0.65, 0.95), v(1.24, 0.66, -0.69), v(0.93, 0.65, -0.63));
    polygon('#bc3841', v(0.85, 0.47, -0.64), v(1.24, 0.66, -0.69), v(1.32, 1.2, -0.88));
    polygon('#272047', v(0, 0.92, 0.43), v(0.46, 0.61, -0.62), v(0, 0.46, -0.82));
    polygon('#56d7cd', v(0, 0.92, 0.43), v(0.32, 0.74, -0.2), v(0, 0.8, -0.31));
    polygon('#79ffe9', v(0.49, 0.56, -0.75), v(0.91, 0.56, -0.75), v(0.73, 0.45, -1.5));
    polygon('#fffae0', v(0.52, 0.56, -0.75), v(0.89, 0.56, -0.75), v(0.71, 0.5, -1.13));
  }
}

export function draw(z, offset, bank) {
  w = innerWidth;
  h = innerHeight;
  const scale = Math.min(devicePixelRatio, 1.5, 1650 / Math.max(w, h));
  if (ctx.canvas.width !== Math.round(w * scale) || ctx.canvas.height !== Math.round(h * scale)) {
    ctx.canvas.width = Math.round(w * scale);
    ctx.canvas.height = Math.round(h * scale);
  }
  ctx.setTransform(scale, 0, 0, scale, 0, 0);
  focal = Math.min(0.78 * h, 1.09 * w);
  camZ = z - 8;
  camY = height(camZ) + (h * 0.392 * 8) / focal;
  const x = center(z) + offset + Math.sign(offset) * split(z);
  camX = x - offset * 0.58;
  sky(z);
  const start = Math.floor(z / 4) * 4;
  for (let i = 48; i >= -1; i--) {
    ctx.globalAlpha = Math.min(1, (49 - i) / 19);
    strip(start + i * 4);
  }
  glider(x, z, bank);
}
