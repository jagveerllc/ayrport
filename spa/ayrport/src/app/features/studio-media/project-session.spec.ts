import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { type Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { GeneratedSound } from './generated-sound';
import { Blob as NodeBlob, File as NodeFile } from 'node:buffer';
import { sha256 } from '@/shared/utils/sha256';
import { ArtEditor } from '../art-editor/art-editor';
import { SoundEditor } from '../sound-editor/sound-editor';
import { RATE } from '../sound-editor/sound-project';
import { ArtStudio } from './art-studio';
import { downloadFile } from './asset-picker';
import { Library, type Asset } from './library';
import { SoundStudio } from './sound-studio';

const png =
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';

async function setup<T extends ArtStudio | SoundStudio>(type: Type<T>) {
  const audio = type === SoundStudio;
  const file = audio
    ? new File(['recording'], 'take.wav', { type: 'audio/wav' })
    : new File([Uint8Array.from(atob(png), (c) => c.charCodeAt(0))], 'art.png', {
        type: 'image/png',
      });
  const first: Asset = {
    id: crypto.randomUUID(),
    assetId: crypto.randomUUID(),
    kind: audio ? 'audio' : 'image',
    version: 1,
    name: 'Source',
    rights: 'First licence',
    tags: [],
    contentType: file.type,
    bytes: file.size,
    sha256: await sha256(file),
    createdAt: '',
    dependencies: [],
    usedBy: [],
  };
  const second = { ...first, id: crypto.randomUUID(), version: 2, rights: 'Second licence' };
  const project: Asset = {
    ...first,
    id: crypto.randomUUID(),
    assetId: crypto.randomUUID(),
    kind: audio ? 'sound' : 'graphics',
    rights: 'Project licence',
    dependencies: [second.id, first.id],
  };

  const fixture = TestBed.createComponent(type);
  fixture.componentRef.setInput('base', '/api/workspaces/arcade/games/sun');
  const library = fixture.debugElement.injector.get(Library);
  vi.spyOn(library, 'all').mockReturnValue([first, second, project]);
  vi.spyOn(library, 'read').mockImplementation(async (_, asset) => ({ asset, file }));
  fixture.detectChanges();
  if (audio)
    TestBed.inject(HttpTestingController).expectOne('/api/workspaces/arcade/usage').flush({});
  const studio = fixture.componentInstance;
  await studio['use']({ asset: first, file });
  await studio['use']({ asset: second, file });
  expect(studio['project']().dependencies).toEqual([first.id, second.id]);
  const download = async (saved: File) => {
    vi.mocked(library.read).mockResolvedValueOnce({ asset: project, file: saved });
    return downloadFile(library, studio.base(), project);
  };
  return { studio, first, second, file, project, download, fixture };
}

describe('Private project references', () => {
  beforeEach(() => {
    vi.stubGlobal('File', NodeFile);
    vi.stubGlobal('Blob', NodeBlob);
    vi.stubGlobal('createImageBitmap', vi.fn().mockResolvedValue({ width: 1, height: 1 }));
    vi.stubGlobal(
      'OfflineAudioContext',
      class {
        async decodeAudioData() {
          return { length: RATE, numberOfChannels: 1, sampleRate: RATE };
        }
      }
    );
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] })
      .overrideComponent(ArtEditor, { set: { template: '', imports: [] } })
      .overrideComponent(SoundEditor, { set: { template: '', imports: [] } });
  });
  afterEach(() => vi.unstubAllGlobals());

  it('unlocks Sound studio when a clip lands before the job list refresh completes', async () => {
    const { studio, fixture, file } = await setup(SoundStudio);
    studio['panel'].set('Generate sound');
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const pending = http.expectOne((r) => r.url.includes('/media-jobs'));
    const panel: GeneratedSound = fixture.debugElement.query(
      By.directive(GeneratedSound)
    ).componentInstance;
    panel.busy.emit(true);
    expect(studio['busy']()).toBe(true);
    panel.accepted.emit({
      file,
      credit: 'Own recording',
      evidence: {
        id: 'result',
        operation: 'audio',
        state: 'accepted',
        model: 'test',
        createdAt: '',
        expiresAt: '',
      },
    });
    await vi.waitFor(() => expect(studio['panel']()).toBeNull());
    fixture.detectChanges();
    expect(studio['busy']()).toBe(false);
    pending.flush({ jobs: [] });
  });

  it('keeps later edits dirty when an earlier project save finishes', async () => {
    const { studio, project, file } = await setup(ArtStudio);
    const snapshot = studio['project']().build();
    await studio['editor']().addImage(file);
    studio['save']({ asset: project, file: snapshot });
    expect(studio['dirty']()).toBe(true);
    expect(studio['project']().previous).toBeUndefined();
    studio['save']({ asset: project, file: studio['project']().build() });
    expect(studio['dirty']()).toBe(false);
    expect(studio['project']().previous).toBe(project);
  });

  it('protects unfinished paths on Library switch and close until explicitly cancelled', async () => {
    const { studio, project } = await setup(ArtStudio);
    const saved = { asset: project, file: studio['project']().build() };
    await studio['use'](saved, true);
    const closed = vi.fn();
    studio.closed.subscribe(closed);
    const s = studio['editor']().s;
    s.pen(true);
    s.addPoint({ x: 8, y: 12 });
    await studio['use'](saved);
    expect(studio['replace']()?.asset).toBe(project);
    studio['close']();
    expect(closed).not.toHaveBeenCalled();
    expect(studio['discard']()).toBe(true);
    s.addPoint({ x: 16, y: 24 });
    expect(studio['replace']()).toBeNull();
    expect(studio['discard']()).toBe(false);
    expect(s.path()).toHaveLength(2);
    s.pen(false);
    studio['close']();
    expect(closed).toHaveBeenCalledOnce();
  });

  it('preserves exact recording versions through reopening, clip deletion, undo and saving', async () => {
    const { studio, first, second, file, project } = await setup(SoundStudio);
    const editor = studio['editor']();
    const local = await editor.addClip(file);
    const [a, b] = editor.clipIds();
    const saved = studio['project']().build();
    await studio['use']({ asset: project, file: saved }, true);
    expect(studio['error']()).toBe('');
    const reopened = JSON.parse(await studio['project']().build().text());
    expect(reopened.sources).toMatchObject([
      { id: a, versionId: first.id },
      { id: b, versionId: second.id },
      { id: local, bytes: btoa('recording') },
    ]);
    editor.s.remove(editor.s.doc().clips[0]);
    expect(studio['project']().dependencies).toEqual([second.id]);
    expect(studio['credits']()).toEqual([second.rights, project.rights]);
    const revised = JSON.parse(await studio['project']().build().text());
    expect(revised.sources[0]).toMatchObject({ id: b, versionId: second.id });
    editor.s.undo();
    expect(studio['project']().dependencies).toEqual([first.id, second.id]);
    const disk = await editor.projectFile().text();
    expect(disk).not.toContain(first.id);
    expect(disk).not.toContain(second.id);
  });

  it('keeps identical pictures linked individually and exports only embedded pixels to disk', async () => {
    const { studio, first, second, file, project } = await setup(ArtStudio);
    const editor = studio['editor']();
    await editor.addImage(file);
    const [a, b] = editor.originalIds();
    const saved = studio['project']().build();
    await studio['use']({ asset: project, file: saved }, true);
    expect(studio['error']()).toBe('');
    expect(JSON.parse(await studio['project']().build().text()).references).toEqual({
      [a]: first.id,
      [b]: second.id,
    });
    const disk = editor.projectFile();
    expect(await disk.text()).not.toContain(first.id);
    expect(await disk.text()).not.toContain(second.id);
    editor.s.select(
      editor.s.layers().find((l) => l.content.kind === 'image' && l.content.original === a)
    );
    editor.s.command('delete');
    expect(studio['project']().dependencies).toEqual([second.id]);
    expect(studio['credits']()).toEqual([second.rights, project.rights]);
    expect(JSON.parse(await studio['project']().build().text()).references).toEqual({
      [b]: second.id,
    });
    editor.s.undo();
    expect(studio['project']().dependencies).toEqual([first.id, second.id]);
    await expect(editor.importProject(saved)).rejects.toThrow(/from Library/);
    await editor.importProject(disk);
    expect(editor.originalIds()).toHaveLength(3);
  });

  it('downloads a Library score with embedded recordings that open offline', async () => {
    const { studio, first, second, download } = await setup(SoundStudio);
    const saved = studio['project']().build();
    const portable = await download(saved);
    expect(portable.name).toMatch(/\.ayr-sound\.json$/);
    expect(await portable.text()).not.toContain(first.id);
    expect(await portable.text()).not.toContain(second.id);
    const editor = studio['editor']();
    const ids = editor.clipIds();
    await editor.importProject(portable);
    expect(editor.clipIds()).toEqual(ids);
    expect(editor.s.doc().originals.map((o) => o.sha256)).toEqual([first.sha256, second.sha256]);
  });

  it('downloads Library artwork with the original pixels and no private references', async () => {
    const { studio, first, second, download } = await setup(ArtStudio);
    const saved = studio['project']().build();
    const portable = await download(saved);
    expect(portable.name).toMatch(/\.ayr-art\.json$/);
    expect(await portable.text()).not.toContain(first.id);
    expect(await portable.text()).not.toContain(second.id);
    const editor = studio['editor']();
    const before = editor.s.doc();
    await editor.importProject(portable);
    expect(editor.s.doc()).toEqual(before);
  });

  it('cancels a pending Library replacement when an artwork edit changes the project', async () => {
    const { studio, project } = await setup(ArtStudio);
    const editor = studio['editor']();
    await studio['use']({ asset: project, file: studio['project']().build() });
    expect(studio['replace']()?.asset).toBe(project);
    editor.s.add('text');
    expect(studio['replace']()).toBeNull();
  });

  it('rejects unknown and mismatched picture versions before replacing the current project', async () => {
    const { studio, second, project } = await setup(ArtStudio);
    const editor = studio['editor']();
    const saved = studio['project']().build();
    const previous = editor.s.doc();
    await studio['use']({ asset: { ...project, dependencies: [second.id] }, file: saved }, true);
    expect(studio['error']()).toContain('missing');
    second.sha256 = '0'.repeat(64);
    await studio['use']({ asset: project, file: saved }, true);
    expect(studio['error']()).toContain('verified');
    expect(editor.s.doc()).toBe(previous);
    expect(studio['project']().previous).toBeUndefined();
  });

  it('retains older artwork permissions without assigning unrecorded links to specific images', async () => {
    const { studio, project } = await setup(ArtStudio);
    const editor = studio['editor']();
    await studio['use']({ asset: project, file: editor.projectFile() }, true);
    expect(studio['error']()).toBe('');
    for (const image of editor.s.doc().images) {
      expect(studio['project']().dependencies).toHaveLength(2);
      expect(JSON.parse(await studio['project']().build().text()).references).toBeUndefined();
      editor.s.select(
        editor.s.layers().find((l) => l.content.kind === 'image' && l.content.original === image.id)
      );
      editor.s.command('delete');
    }
    expect(studio['project']().dependencies).toEqual([]);
  });

  it('keeps an older licence when a new copy of the same version is removed after reopening', async () => {
    const { studio, project, first, file, download } = await setup(ArtStudio);
    const editor = studio['editor']();
    editor.s.command('delete');
    const [original] = editor.originalIds();
    project.dependencies = [first.id];
    await studio['use']({ asset: project, file: editor.projectFile() }, true);
    await studio['use']({ asset: first, file });
    const [, copy] = editor.originalIds();
    await editor.addImage(file);
    const revision = studio['project']().build();
    expect(JSON.parse(await revision.text())).toMatchObject({
      references: { [copy]: first.id },
      legacy: { images: [original], versions: [first.id] },
    });
    expect(await (await download(revision)).text()).not.toContain(first.id);
    await studio['use']({ asset: project, file: revision }, true);
    expect(studio['error']()).toBe('');
    const remove = (id: string) => {
      editor.s.select(
        editor.s.layers().find((l) => l.content.kind === 'image' && l.content.original === id)
      );
      editor.s.command('delete');
    };
    remove(copy);
    expect(studio['project']().dependencies).toEqual([first.id]);
    expect(studio['credits']()).toContain(first.rights);
    const next = studio['project']().build();
    await studio['use']({ asset: project, file: next }, true);
    expect(studio['error']()).toBe('');
    remove(original);
    expect(editor.originalIds()).toHaveLength(1);
    expect(studio['project']().dependencies).toEqual([]);
    expect(studio['credits']()).not.toContain(first.rights);
  });
});
