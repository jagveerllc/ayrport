import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DraftPreview } from './draft-preview';

const base = '/api/workspaces/editor/works/title';
const first = '12345678-1234-1234-1234-567890abcdef';
const second = '87654321-1234-1234-1234-567890abcdef';
const started = (id: string) => {
  const origin = `https://t-${id.replaceAll('-', '')}.works.example`;
  return {
    launchId: id,
    releaseId: null,
    address: `${origin}/__ayr/#${'e'.repeat(64)}`,
    origin,
    entry: 'index.html',
    expiresAt: new Date(Date.now() + 120000).toISOString(),
  };
};

describe('The draft as it plays', () => {
  let http: HttpTestingController;
  let preview: DraftPreview;
  const conflictAt = vi.fn();
  const snapshot = {
    author: 'editor',
    base,
    revision: 'r',
    releaseRevision: '2',
    releaseId: null,
    selection: '',
    fingerprint: 'one',
  };
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    conflictAt.mockClear();
    preview = TestBed.runInInjectionContext(
      () =>
        new DraftPreview({
          flushAndSnapshot: async () => snapshot,
          isCurrent: () => true,
          conflictAt,
        })
    );
  });
  afterEach(() => http.verify());

  const asked = () => vi.waitFor(() => http.expectOne({ method: 'POST', url: base + '/builds' }));
  const ended = async (id: string) =>
    (
      await vi.waitFor(() => http.expectOne({ method: 'DELETE', url: `${base}/builds/${id}` }))
    ).flush(null);

  it('starts exactly what is saved, and ends the start before it', async () => {
    const start = preview.start();
    expect(preview.starting()).toBe(true);
    const request = await asked();
    expect(request.request.body).toEqual({ revision: 'r', releaseRevision: '2' });
    request.flush(started(first));
    await start;
    expect(preview.test()?.launchId).toBe(first);
    expect(preview.starting()).toBe(false);

    const again = preview.start();
    (await asked()).flush(started(second));
    await ended(first);
    await again;
    expect(preview.test()?.launchId).toBe(second);

    const stop = preview.stop();
    await ended(second);
    await stop;
    expect(preview.test()).toBeNull();
  });

  it('ends a start whose answer comes after a stop', async () => {
    const start = preview.start();
    const request = await asked();
    await preview.stop();
    request.flush(started(first));
    await ended(first);
    await start;
    expect(preview.test()).toBeNull();
    expect(preview.starting()).toBe(false);
  });

  it('never opens an address outside the origin of the start', async () => {
    const start = preview.start();
    (await asked()).flush({ ...started(first), origin: location.origin });
    await ended(first);
    await start;
    expect(preview.test()).toBeNull();
    expect(preview.problem()).not.toBe('');
  });

  it('says why the draft doesn’t play, and offers a comparison when somebody else changed it', async () => {
    let start = preview.start();
    (await asked()).flush(
      { code: 'draft-not-playable', detail: 'The page index.html isn’t there.' },
      { status: 400, statusText: 'Bad Request' }
    );
    await start;
    expect(preview.problem()).toBe('The page index.html isn’t there.');
    expect(conflictAt).not.toHaveBeenCalled();

    start = preview.start();
    expect(preview.problem()).toBe('');
    (await asked()).flush({ code: 'draft-conflict' }, { status: 409, statusText: 'Conflict' });
    await start;
    expect(conflictAt).toHaveBeenCalledWith(snapshot);
  });
});
