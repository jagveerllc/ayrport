import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { sha256 } from '@/shared/utils/sha256';
import { assetsPath, Library, type Asset } from './library';
import { placementIssue } from './art-studio';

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
  it('blocks incorrect crops and rejects vectors for raster destinations', () => {
    const raster = new File(['x'], 'art.png', { type: 'image/png' });
    const vector = new File(['x'], 'art.svg', { type: 'image/svg+xml' });
    expect(placementIssue(raster, 100, 100, 'Graphic set')).toContain('320');
    expect(placementIssue(raster, 400, 128, 'Logo')).toBe('');
    expect(placementIssue(raster, 128, 127, 'Logo')).toContain('128');
    expect(placementIssue(raster, 180, 320, 'Graphic set')).toBe('');
    expect(placementIssue(vector, 400, 400, 'Track cover')).toContain('PNG');
    expect(placementIssue(vector, 400, 400, 'Logo')).toContain('PNG');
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
