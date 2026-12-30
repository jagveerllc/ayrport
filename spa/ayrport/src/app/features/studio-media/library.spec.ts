import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { sha256 } from '@/shared/utils/sha256';
import { assetsPath, Library, type Asset } from './library';

const base = '/api/workspaces/arcade/games/sun';
const path = '/api/workspaces/arcade/assets';
describe('Workspace artwork', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      providers: [Library, provideHttpClient(), provideHttpClientTesting()],
    })
  );
  afterEach(() => TestBed.inject(HttpTestingController).verify());
  it('resolves artwork in this workspace only', () => {
    expect(assetsPath(base)).toBe(path);
    expect(() => assetsPath('https://untrusted.example' + base)).toThrow();
    expect(() => assetsPath(base + '/media')).toThrow();
  });
  it('retains old pinned versions and refuses a changed object', async () => {
    const http = TestBed.inject(HttpTestingController);
    const library = TestBed.inject(Library);
    const digest = await sha256(new Blob(['a']));
    const original: Asset = {
      id: 'v1',
      version: 1,
      assetId: 'logical',
      bytes: 1,
      createdAt: '',
      name: 'Ridge',
      rights: 'Internal only',
      kind: 'image',
      tags: [],
      dependencies: [],
      usedBy: [],
      sha256: digest,
      contentType: 'image/png',
    };
    const load = library.list(base);
    http.expectOne(path).flush([original, { ...original, id: 'v2', version: 2 }]);
    await load;
    expect(library.latest().map((a) => a.id)).toEqual(['v2']);
    expect(library.all().length).toBe(2);
    const read = library.read(base, original);
    http.expectOne(path + '/v1').flush(new Blob(['b']));
    await expect(read).rejects.toThrow(/verified/);
  });
});
