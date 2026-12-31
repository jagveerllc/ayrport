import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { computed } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { unzipSync } from 'fflate';
import { sha256 } from '@/shared/utils/sha256';
import { ArtifactCandidate, buildStatic } from './candidate';
import type { ArtifactProject } from './project';

const base = '/api/workspaces/editor/works/title';
const id = '12345678-1234-1234-1234-567890abcdef';
const session = () => ({
  id,
  embedUrl:
    'https://t-' + id.replaceAll('-', '') + '.games.example/__launch#ticket=' + 'e'.repeat(64),
  expiresAt: new Date(Date.now() + 120000).toISOString(),
});
const project = (): ArtifactProject => ({
  kit: 'artifact-v1',
  recipe: 'static-v1',
  files: [{ path: 'index.html', text: 'Page' }],
});

describe('Static builds', () => {
  it('rejects an empty preview entry even with a valid main page', async () => {
    const tree = project();
    tree.files.push({ path: 'previews/intro/index.html', text: '' });
    await expect(buildStatic(tree, async () => new Blob())).rejects.toThrow('preview index.html');
  });

  it('keeps exact text and media, inserts only the reviewed default, and rejects changed bytes', async () => {
    const asset = new Blob([new Uint8Array([0, 255, 7])]);
    const hash = await sha256(asset);
    const tree = project();
    tree.files.push({ path: 'cover.png', sha256: hash });
    const pending = buildStatic(tree, async () => asset);
    tree.files[0] = { path: 'index.html', text: 'Later edit' };
    const file = await pending;
    const entries = unzipSync(new Uint8Array(await file.arrayBuffer()));
    expect(Object.keys(entries)).toEqual(['index.html', 'cover.png', 'ayrport-game.json']);
    expect(new TextDecoder().decode(entries['index.html'])).toBe('Page');
    expect(new TextDecoder().decode(entries['ayrport-game.json'])).toBe(
      '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}\n'
    );
    expect(entries['cover.png']).toEqual(new Uint8Array([0, 255, 7]));
    await expect(buildStatic(tree, async () => new Blob(['wrong']))).rejects.toThrow();
    await expect(buildStatic({ ...tree, recipe: 'web-v1' }, async () => asset)).rejects.toThrow();
  });
});

describe('Private candidate review', () => {
  let http: HttpTestingController;
  let candidate: ArtifactCandidate;
  let valid: boolean;
  const accepted = vi.fn();
  const conflictAt = vi.fn();
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    valid = true;
    accepted.mockClear();
    conflictAt.mockClear();
    candidate = TestBed.runInInjectionContext(
      () =>
        new ArtifactCandidate(
          {
            flushAndSnapshot: async () => ({
              author: 'editor',
              base,
              revision: 'r',
              releaseRevision: '2',
              releaseId: null,
              selection: '',
              fingerprint: 'one',
            }),
            isCurrent: () => valid,
            file: async () => new Blob(),
            acceptOwnRelease: accepted,
            conflictAt,
          },
          project
        )
    );
  });
  afterEach(() => http.verify());

  const launch = async () => {
    const call = candidate.start();
    const start = await vi.waitFor(() => http.expectOne({ method: 'POST', url: base + '/builds' }));
    expect(start.request.body).toEqual({ revision: 'r', releaseRevision: '2' });
    start.flush(session());
    await call;
  };
  const stop = async () => {
    const removal = await vi.waitFor(() =>
      http.expectOne({ method: 'DELETE', url: base + '/builds/' + id })
    );
    removal.flush(null);
  };
  it.each(['builds', 'uploads'])(
    'offers comparison after a draft conflict on %s',
    async (route) => {
      if (route === 'uploads') await launch();
      const request = route === 'builds' ? candidate.start() : candidate.saveVersion();
      const pending = await vi.waitFor(() => http.expectOne(base + '/' + route));
      pending.flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
      await expect(request).rejects.toMatchObject({ status: 409 });
      expect(conflictAt).toHaveBeenCalledWith(
        expect.objectContaining({ revision: 'r', releaseRevision: '2' })
      );
      expect(accepted).not.toHaveBeenCalled();
      if (route === 'uploads') {
        const cancellation = candidate.cancel();
        await stop();
        await cancellation;
      }
    }
  );
  it('keeps testing private and refuses to promote a changed draft', async () => {
    const ready = computed(() => candidate.current());
    expect(ready()).toBe(false);
    await launch();
    expect(ready()).toBe(true);
    valid = false;
    await expect(candidate.saveVersion()).rejects.toThrow(/changed/);
    expect(accepted).not.toHaveBeenCalled();
    const cancellation = candidate.cancel();
    await stop();
    await cancellation;
    expect(candidate.preview()).toBeNull();
  });
  it('cancels a test even when the ticket arrived after a newer edit', async () => {
    const call = candidate.start();
    const start = await vi.waitFor(() => http.expectOne(base + '/builds'));
    valid = false;
    start.flush(session());
    await stop();
    await expect(call).rejects.toThrow(/changed/);
    expect(candidate.preview()).toBeNull();
  });
  it('rejects launch URLs outside the bound test origin', async () => {
    const call = candidate.start();
    const start = await vi.waitFor(() => http.expectOne(base + '/builds'));
    start.flush({ ...session(), embedUrl: location.origin + '/__launch' });
    await stop();
    await expect(call).rejects.toThrow(/isolated/);
  });
  it('submits the tested bytes with all conditions and never activates the version', async () => {
    await launch();
    const call = candidate.saveVersion();
    const upload = http.expectOne({ method: 'POST', url: base + '/uploads' });
    expect(upload.request.headers.get('If-Ayrport-Draft-Revision')).toBe('r');
    expect(upload.request.headers.get('If-Ayrport-Release-Revision')).toBe('2');
    expect(upload.request.headers.get('If-Ayrport-Build')).toBe(id);
    expect(upload.request.headers.get('Ayrport-Release-Schema')).toBe('3');
    expect(await sha256(upload.request.body)).toBe(
      await sha256(await buildStatic(project(), async () => new Blob()))
    );
    upload.flush({ status: 'Ready', releaseId: 'saved' });
    await expect(call).resolves.toBe('saved');
    expect(accepted).toHaveBeenCalledTimes(1);
    expect(candidate.preview()).toBeNull();
  });
  it('leaves the test to the server while its version is saved, also when the page closes', async () => {
    await launch();
    const call = candidate.saveVersion();
    expect(candidate.saving()).toBe(true);
    await candidate.cancel();
    http.expectNone({ method: 'DELETE' });
    http
      .expectOne({ method: 'POST', url: base + '/uploads' })
      .flush({ status: 'Failed', detail: 'No' });
    await expect(call).rejects.toThrow();
    expect(candidate.saving()).toBe(false);
  });
});
