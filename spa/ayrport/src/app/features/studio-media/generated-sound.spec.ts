import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { GeneratedSound } from './generated-sound';

const base = '/api/workspaces/one/games/story';
const endpoint = base + '/media-jobs';
const offer = {
  enabled: true,
  model: 'licensed',
  notice: 'terms',
  disclosure: 'Test provider',
  voices: ['reader'],
  languages: ['en-US'],
  maxCostMicros: 100,
};
const data = {
  voice: offer,
  jobs: [
    {
      id: 'earlier',
      operation: 'voice',
      model: 'wrong paragraph',
      state: 'ready',
      transcriptSha256: '0'.repeat(64),
    },
    { id: 'other', operation: 'image', model: 'image model', state: 'ready' },
  ],
};

describe('Narration consent', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] })
  );
  afterEach(() => TestBed.inject(HttpTestingController).verify());
  it('only sends one explicitly confirmed paragraph with reviewed settings', async () => {
    const fixture = TestBed.createComponent(GeneratedSound);
    const http = TestBed.inject(HttpTestingController);
    const ref = fixture.componentRef;
    ref.setInput('base', base);
    ref.setInput('mode', 'voice');
    ref.setInput('text', 'Before editing');
    const root: HTMLElement = fixture.nativeElement;
    const button = (name: string) =>
      Array.from(root.querySelectorAll('button')).find((b) => b.textContent.trim() === name);
    fixture.detectChanges();
    await vi.waitFor(() => http.expectOne(endpoint).flush(data));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.textContent).not.toContain('image model');
    expect(root.textContent).not.toContain('wrong paragraph');
    for (const select of root.querySelectorAll('select')) {
      select.selectedIndex = 1;
      select.dispatchEvent(new Event('change'));
    }
    fixture.detectChanges();
    button('Review paragraph')!.click();
    fixture.detectChanges();
    expect(button('Approve and send')!.disabled).toBe(true);
    ref.setInput('text', 'After editing');
    fixture.detectChanges();
    expect(button('Approve and send')).toBeUndefined();
    button('Back')!.click();
    fixture.detectChanges();
    button('Review paragraph')!.click();
    fixture.detectChanges();
    root.querySelector<HTMLInputElement>('input[type="checkbox"]')!.click();
    fixture.detectChanges();
    button('Approve and send')!.click();
    const sent = http.expectOne(endpoint);
    expect(sent.request.body).toEqual({
      operation: 'voice',
      prompt: 'After editing',
      voice: 'reader',
      language: 'en-US',
      pace: 1,
      approved: true,
      rights: true,
      notice: 'terms',
      requestId: expect.any(String),
    });
    sent.flush({ id: 'pending', state: 'reserved' });
    await vi.waitFor(() => http.expectOne(endpoint).flush(data));
    await fixture.whenStable();
  });
});
