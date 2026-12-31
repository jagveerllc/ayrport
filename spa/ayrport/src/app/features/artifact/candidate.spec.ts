import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { computed } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ArtifactCandidate } from './candidate';

const base = '/api/workspaces/editor/works/title';
const id = '12345678-1234-1234-1234-567890abcdef';
const origin = `https://t-${id.replaceAll('-', '')}.works.example`;
const test = () => ({
  launchId: id,
  releaseId: null,
  address: `${origin}/__ayr/#${'e'.repeat(64)}`,
  origin,
  entry: 'index.html',
  expiresAt: new Date(Date.now() + 120000).toISOString(),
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
        new ArtifactCandidate({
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
          acceptOwnRelease: accepted,
          conflictAt,
        })
    );
  });
  afterEach(() => http.verify());

  const launch = async () => {
    const call = candidate.start();
    const start = await vi.waitFor(() => http.expectOne({ method: 'POST', url: base + '/builds' }));
    expect(start.request.body).toEqual({ revision: 'r', releaseRevision: '2' });
    start.flush(test());
    await call;
  };
  const stop = async () => {
    const removal = await vi.waitFor(() =>
      http.expectOne({ method: 'DELETE', url: base + '/builds/' + id })
    );
    removal.flush(null);
  };
  it.each(['builds', 'versions'])(
    'offers comparison after a draft conflict on %s',
    async (route) => {
      if (route === 'versions') await launch();
      const request = route === 'builds' ? candidate.start() : candidate.saveVersion();
      const pending = await vi.waitFor(() => http.expectOne(base + '/' + route));
      pending.flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
      await expect(request).rejects.toMatchObject({ status: 409 });
      expect(conflictAt).toHaveBeenCalledWith(
        expect.objectContaining({ revision: 'r', releaseRevision: '2' })
      );
      expect(accepted).not.toHaveBeenCalled();
      if (route === 'versions') {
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
    start.flush(test());
    await stop();
    await expect(call).rejects.toThrow(/changed/);
    expect(candidate.preview()).toBeNull();
  });
  it('rejects launch URLs outside the bound test origin', async () => {
    const call = candidate.start();
    const start = await vi.waitFor(() => http.expectOne(base + '/builds'));
    start.flush({ ...test(), origin: location.origin });
    await stop();
    await expect(call).rejects.toThrow(/wrong origin/);
  });
  it('makes a version of exactly the tested draft and never activates it', async () => {
    await launch();
    const call = candidate.saveVersion();
    expect(candidate.saving()).toBe(true);
    const version = http.expectOne({ method: 'POST', url: base + '/versions' });
    expect(version.request.body).toEqual({ revision: 'r', releaseRevision: 2 });
    version.flush({ id: 'made', status: 'Processing' });
    const status = await vi.waitFor(
      () => http.expectOne('/api/workspaces/editor/uploads/made'),
      5000
    );
    status.flush({ id: 'made', status: 'Ready', releaseId: 'saved' });
    await stop();
    await expect(call).resolves.toBe('saved');
    expect(accepted).toHaveBeenCalledTimes(1);
    expect(candidate.preview()).toBeNull();
    expect(candidate.saving()).toBe(false);
  });
  it('says what is wrong with the project and keeps the test', async () => {
    await launch();
    const call = candidate.saveVersion();
    http
      .expectOne({ method: 'POST', url: base + '/versions' })
      .flush({ status: 'Failed', detail: 'The cover is missing.' });
    await expect(call).rejects.toThrow('The cover is missing.');
    expect(candidate.preview()).not.toBeNull();
    expect(candidate.saving()).toBe(false);
    void candidate.cancel();
    await stop();
  });
});
