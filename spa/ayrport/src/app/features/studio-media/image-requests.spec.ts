import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ImageRequests } from './image-requests';

describe('Image job review', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  it('clears the reviewed prompt when switching to a title with identical provider terms', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(ImageRequests);
    const http = TestBed.inject(HttpTestingController);
    const editor = fixture.componentInstance;
    fixture.componentRef.setInput('editor', { addImage: vi.fn() });
    fixture.componentRef.setInput('revision', 1);
    async function load(base: string) {
      fixture.componentRef.setInput('base', base);
      fixture.detectChanges();
      http.expectOne(base + '/media-jobs?scope=image&page=1').flush({
        capability: { enabled: true, notice: 'terms' },
        jobs: [],
      });
      await fixture.whenStable();
    }
    await load('/api/workspaces/one/games/a');
    editor['prompt'] = 'The first story';
    editor['review']();
    await fixture.whenStable();
    const approval = editor['request']()!;
    expect(approval.prompt).toBe('The first story');
    await load('/api/workspaces/one/games/b');
    expect(editor['request']()).toBeNull();
    expect(editor['prompt']).toBe('');
    editor['send'](approval);
    http.expectNone((r) => r.method === 'POST');
  });

  it('includes edits under image scope and drops an open preview when the game changes', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(ImageRequests);
    const http = TestBed.inject(HttpTestingController);
    const addImage = vi.fn();
    const root: HTMLElement = fixture.nativeElement;
    const button = (name: string) =>
      Array.from(root.querySelectorAll('button')).find((b) => b.textContent.trim() === name);
    const base = '/api/workspaces/one/games/story';
    const list = '/media-jobs?scope=image&page=1';
    const capability = { enabled: true, notice: 'terms' };
    const edit = {
      id: 'picture',
      operation: 'edit',
      state: 'ready',
      notice: 'terms',
      model: 'licensed',
      createdAt: '2026-01-01T10:00:00Z',
      expiresAt: '2099-01-01T10:00:00Z',
    };
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:picture');
    const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('editor', { addImage });
    fixture.componentRef.setInput('revision', 1);
    fixture.detectChanges();
    http.expectOne(base + list).flush({ capability, jobs: [edit] });
    await fixture.whenStable();
    fixture.detectChanges();
    button('Preview')!.click();
    http
      .expectOne(base + '/media-jobs/picture/result')
      .flush(new Blob(['image'], { type: 'image/png' }));
    await fixture.whenStable();
    fixture.detectChanges();
    button('Use as a new layer')!.click();
    const accepted = http.expectOne(base + '/media-jobs/picture/accept');
    fixture.componentRef.setInput('base', base + '-next');
    fixture.detectChanges();
    expect(revoke).toHaveBeenCalledWith('blob:picture');
    http.expectOne(base + '-next' + list).flush({ capability, jobs: [] });
    accepted.flush({ ...edit, state: 'accepted' });
    await fixture.whenStable();
    http.expectNone(base + '-next' + list);
    expect(addImage).not.toHaveBeenCalled();
  });
});
