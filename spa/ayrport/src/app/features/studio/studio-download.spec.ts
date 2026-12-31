import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { StudioDownloadComponent } from './studio-download';
import type { StudioWork } from './studio-work';

const base = '/api/workspaces/ws_1/works/w-1';
const work = { id: 'w-1', stateToken: 'one', audience: 'Team', download: false } as StudioWork;

function render(given: Partial<StudioWork> = {}, canEdit = true) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting()],
  });
  const fixture = TestBed.createComponent(StudioDownloadComponent);
  const reread = vi.fn().mockResolvedValue(null);
  const saved = vi.fn();
  fixture.componentInstance.saved.subscribe(saved);
  for (const [name, value] of Object.entries({
    base,
    work: { ...work, ...given },
    canEdit,
    reread,
  }))
    fixture.componentRef.setInput(name, value);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    element,
    fixture,
    reread,
    saved,
    http: TestBed.inject(HttpTestingController),
    control: element.querySelector<HTMLInputElement>('[role="switch"]'),
    settle: async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    },
  };
}

describe('StudioDownloadComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('is off at first, and saves only itself', async () => {
    const { control, http, saved, settle } = render();
    expect(control!.checked).toBe(false);
    control!.click();
    control!.click();
    const request = http.expectOne({ method: 'PUT', url: base });
    expect(request.request.body).toEqual({
      stateToken: 'one',
      audience: 'Team',
      download: true,
    });
    const answer = { ...work, stateToken: 'two', download: true };
    request.flush(answer);
    await settle();
    expect(saved).toHaveBeenCalledExactlyOnceWith(answer);
  });

  it('looks at the title again when somebody else changed it', async () => {
    const { control, element, http, reread, saved, settle } = render({ download: true });
    expect(control!.checked).toBe(true);
    control!.click();
    http.expectOne(base).flush({ code: 'work-conflict' }, { status: 409, statusText: 'Conflict' });
    await settle();
    expect(reread).toHaveBeenCalledOnce();
    expect(saved).not.toHaveBeenCalled();
    expect(control!.checked).toBe(true);
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('Somebody else');
  });

  it('isn’t there for a title for sale, and only shows who can’t change it', () => {
    expect(render({ paid: true }).control).toBeNull();
    TestBed.resetTestingModule();
    expect(render({}, false).control!.disabled).toBe(true);
  });
});
