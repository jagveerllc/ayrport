import { corner, sizeFrom } from './art-resize';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { readProject, stored } from './art-files';
import {
  type Artwork,
  blank,
  edit,
  layer,
  maxProjectBytes,
  pose,
  proposed,
  sample,
  validate,
} from './art-project';
import { ArtSession } from './art-session';
import { vector, vectorIssue } from './art-svg';
import { orbit, tide } from './art-templates';

describe('Layered art', () => {
  afterEach(() => vi.unstubAllGlobals());

  const image =
    'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';

  it.each(['blank', 'orbit', 'tide', 'import'])(
    'starts %s with its own undo and redo history',
    async (action) => {
      const session = new ArtSession();
      session.add('text');
      session.add('ellipse');
      session.undo();
      expect(session.canUndo()).toBe(true);
      expect(session.canRedo()).toBe(true);
      if (action === 'import') {
        await session.open({
          size: 100,
          text: async () => JSON.stringify(blank(500, 350)),
        } as File);
      } else session.template(action);
      expect(session.canUndo()).toBe(false);
      expect(session.canRedo()).toBe(false);
      const current = session.doc();
      session.undo();
      session.undo(true);
      expect(session.doc()).toBe(current);
      session.add('rectangle');
      session.undo();
      session.undo();
      expect(session.doc()).toBe(current);
    }
  );

  it('leaves the current project and its undo history intact after a failed import', async () => {
    const session = new ArtSession();
    const initial = session.doc();
    session.add('text');
    const edited = session.doc();
    await expect(session.open({ size: 10, text: async () => '{}' } as File)).rejects.toThrow();
    expect(session.doc()).toBe(edited);
    session.undo();
    expect(session.doc()).toBe(initial);
  });

  it('tracks original IDs in source order through duplicates, deletion, undo and replacement', async () => {
    vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue({ width: 1, height: 1 }));
    const bytes = Uint8Array.from(atob(image), (c) => c.charCodeAt(0));
    const file = {
      size: bytes.length,
      name: 'photo.png',
      arrayBuffer: async () => bytes.buffer,
    } as File;
    const session = new ArtSession();
    const first = await session.picture(file, 'Creator');
    const second = await session.picture(file, 'Creator');
    expect(first).not.toBe(second);
    expect(session.originalBytes(first)).toEqual(bytes);
    session.originalBytes(first).fill(0);
    expect(session.originalBytes(first)).toEqual(bytes);
    expect(session.originalIds()).toEqual([first, second]);
    session.command('down');
    session.command('copy');
    session.command('delete');
    expect(session.originalIds()).toEqual([first, second]);
    session.select(
      session.layers().find((l) => l.content.kind === 'image' && l.content.original === first)
    );
    session.command('delete');
    expect(session.originalIds()).toEqual([second]);
    session.undo();
    expect(session.originalIds()).toEqual([first, second]);
    session.undo(true);
    expect(session.originalIds()).toEqual([second]);
    session.reset();
    expect(session.originalIds()).toEqual([]);
    expect(() => session.originalBytes(first)).toThrow(/no longer/);
  });

  it('opens a portable source, edits the title alone and retains the original, crop, mask and timing', async () => {
    vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue({ width: 1, height: 1 }));
    const doc = tide();
    const photo = layer(
      'Original',
      {
        kind: 'image',
        original: 'original',
        crop: { left: 10, right: 5, top: 2, bottom: 0 },
        brightness: 120,
        contrast: 80,
        saturation: 100,
      },
      12,
      15,
      800,
      700
    );
    photo.mask = 'diamond';
    photo.keys = [{ ...pose(photo), x: 25, at: 380 }];
    doc.images.push({ id: 'original', bytes: image, credit: 'Photographer' });
    doc.layers.unshift(photo);
    const session = new ArtSession();
    const bytes = stored(doc);
    await session.open({
      size: bytes.length,
      text: async () => new TextDecoder().decode(bytes),
    } as File);
    const title = session.layers().at(-1)!;
    session.select(title);
    session.patch({ content: { kind: 'text', font: 'serif', text: 'Another day', bold: true } });
    expect(session.doc().layers.at(-1)!.content).toMatchObject({ text: 'Another day' });
    expect(session.doc().layers.slice(0, -1)).toEqual(doc.layers.slice(0, -1));
    expect(session.doc().images).toEqual(doc.images);
    session.undo();
    expect(session.doc()).toEqual(doc);
  });

  it('checks structure, dimensions, counts and embedded bytes before loading pictures', async () => {
    const decode = vi.fn();
    vi.stubGlobal('createImageBitmap', decode);
    const from = (project: unknown) =>
      readProject({ size: 120, text: async () => JSON.stringify(project) } as File);
    await expect(readProject({ size: maxProjectBytes + 1 } as File)).rejects.toThrow(/32 MiB/);
    await expect(
      from({
        ...blank(),
        images: [{ id: 'x', bytes: btoa('<svg onload="alert()"/>'), credit: '' }],
      })
    ).rejects.toThrow(/still PNG/);
    await expect(
      from({ ...blank(), images: [{ id: 'x', bytes: 'https://bad.example', credit: '' }] })
    ).rejects.toThrow();
    await expect(
      from({ ...blank(), layers: [{ ...tide().layers[0], onclick: 'evil()' }] })
    ).rejects.toThrow();
    expect(decode).not.toHaveBeenCalled();
    expect(() => validate(blank(5001, 5000))).toThrow();
    expect(() => validate(blank(8193, 1))).toThrow();
    expect(() => validate({ ...blank(), layers: Array(65).fill(null) })).toThrow();
    expect(() =>
      validate({ ...blank(), layers: [{ ...tide().layers[0], x: Infinity }] })
    ).toThrow();
  });

  it('applies selected geometry and color proposals as one history step', () => {
    const session = new ArtSession();
    const doc = session.doc();
    const [a, b, c] = doc.layers;
    session.select(a);
    session.select(b, true);
    const change = { id: a.id, fill: '#345678', width: 1700 };
    for (const bad of [
      { id: c.id, x: 10 },
      { id: a.id, x: 10 },
      { id: b.id, keys: [] },
      { id: b.id, x: NaN },
      { id: b.id, fill: 'url(https://bad.example)' },
      { id: b.id, content: { kind: 'image' } },
      JSON.parse('{"id":"' + b.id + '","__proto__":{"x":1}}'),
    ]) {
      expect(() => session.proposals([change, bad])).toThrow();
      expect(session.doc()).toBe(doc);
    }
    session.proposals([change, { id: b.id, gradient: '#abcdef' }]);
    expect(session.doc().layers[0]).toMatchObject(change);
    expect(session.doc().layers[1].gradient).toBe('#abcdef');
    session.undo();
    expect(session.doc()).toBe(doc);
    session.undo(true);
    expect(session.doc().layers[0]).toMatchObject(change);
  });

  it('groups, reorders and moves layers without mutating base poses away from time zero', () => {
    const s = new ArtSession();
    const [a, b, c] = s.doc().layers;
    s.select(a);
    s.select(b, true);
    s.command('group');
    s.select(s.layers()[1]);
    s.command('up');
    expect(
      s
        .doc()
        .layers.slice(0, 3)
        .map((l) => l.id)
    ).toEqual([c.id, a.id, b.id]);
    s.seek(250);
    s.nudge(50, 20);
    expect(s.selected().map((l) => l.x)).toEqual([a.x + 50, b.x + 50]);
    expect(s.doc().layers[1].x).toBe(a.x);
    s.command('unkey');
    expect(s.doc().layers[2].keys).toEqual(b.keys);
    s.command('ungroup');
    s.select(s.layers()[1]);
    expect(s.ids()).toEqual([a.id]);
  });

  it('paints a pen path in its own bounds and keeps independent copies', () => {
    const s = new ArtSession();
    s.reset();
    s.pen(true);
    s.addPoint({ x: 12, y: 45 });
    s.addPoint({ x: 12, y: 90 });
    s.addPoint({ x: 30, y: 45 });
    s.finish(true);
    expect(s.active()).toMatchObject({ x: 12, y: 45, width: 18, height: 45 });
    s.command('copy');
    s.patch({ mask: 'ellipse' });
    expect(s.doc().layers[0].mask).toBe('none');
    s.command('delete');
    expect(vector(s.doc())).toContain('d="M-9 -22.5 L-9 22.5 L9 -22.5 Z"');
  });
});

describe('Trusted vector compiler', () => {
  it('uses matching base geometry, interpolation and loop times for translation, rotation and opacity', () => {
    const base = layer('A', { kind: 'rectangle' }, 0, 10, 10, 20);
    const animated = edit(base, { x: 200, rotation: 90, opacity: 0 }, 400);
    expect(sample(animated, 200)).toMatchObject({ x: 100, rotation: 45, opacity: 0.5 });
    expect(sample(animated, 1000)).toMatchObject(pose(base));
    const doc: Artwork = { ...blank(), layers: [animated] };
    const svg = vector(doc);
    expect(svg).toContain('values="5 20;205 20;5 20" keyTimes="0;0.4;1"');
    expect(svg).toContain('type="rotate" values="0;90;0"');
    expect(svg).toContain('attributeName="opacity" values="1;0;1"');
    const poster = svg.replace(/<animate[^>]+\/>/g, '');
    expect(poster).toEqual(vector({ ...doc, layers: [base] }));
  });

  it('emits only internal gradient references and trusted geometry, regardless of labels', () => {
    const doc = orbit();
    doc.layers[0].name = '</g><script>alert(1)</script>';
    doc.alt = 'https://bad.example';
    const xml = vector(doc);
    expect(xml).toContain('url(#g0)');
    expect(xml).not.toMatch(/script|href|bad\.example|<image|<foreignObject|style=/);
    doc.layers[0].fill = '#123456" onload="alert()';
    expect(() => vector(doc)).toThrow();
    expect(() => proposed(doc, [], 0, [])).toThrow();
  });

  it('explains unsupported effects and enforces size after compilation', () => {
    const doc = tide();
    expect(vectorIssue(doc)).toContain('editable text');
    doc.layers.at(-1)!.hidden = true;
    expect(vector(doc)).toContain('<animateTransform');
    doc.layers[0].mask = 'round';
    expect(() => vector(doc)).toThrow(/masks/);
    const points = Array.from({ length: 512 }, (_, i) => ({ x: i / 511, y: (511 - i) / 511 }));
    const layers = Array.from({ length: 64 }, () =>
      layer('Line', { kind: 'path', points, closed: false, line: 1 }, 1, 2, 1500, 1000)
    );
    expect(() => vector({ ...blank(), layers })).toThrow(/512 KiB/);
  });
});

describe('Corner gestures', () => {
  it('keeps the opposite corner of a rotated layer anchored', () => {
    const box = { ...layer('Rotated', { kind: 'rectangle' }, 0, 0, 40, 20), rotation: 90 };
    const grip = corner(box, { x: 10, y: 30 }, 1)!;
    expect(grip).toEqual({ x: 1, y: 1 });
    const next = { ...box, ...sizeFrom(box, grip, { x: -10, y: 20 }, true) };
    expect(next.width).toBeCloseTo(60);
    expect(next.height).toBeCloseTo(30);
    expect(corner(next, { x: 30, y: -10 }, 1)).toEqual({ x: -1, y: -1 });
  });
});
