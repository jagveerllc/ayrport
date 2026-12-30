import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { sha256 } from '@/shared/utils/sha256';
import { GeneratedSound } from './generated-sound';

const base = '/api/workspaces/one/games/story';
const endpoint = base + '/media-jobs';
const voices = endpoint + '?scope=voice&page=1';
const offer = {
  enabled: true,
  model: 'licensed',
  notice: 'terms',
  disclosure: 'Test provider',
  voices: ['reader'],
  languages: ['en-US'],
  maxCostMicros: 100,
};
const earlier = {
  id: 'earlier',
  operation: 'voice',
  model: 'wrong paragraph',
  state: 'ready',
  transcriptSha256: '0'.repeat(64),
  notice: offer.notice,
  voice: 'reader',
  language: 'en-US',
  createdAt: '2026-01-01T10:00:00Z',
  expiresAt: '2099-01-01T10:00:00Z',
};
const data = {
  voice: offer,
  jobs: [earlier, { id: 'other', operation: 'image', model: 'image model', state: 'ready' }],
};

describe('Narration consent', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] })
  );
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    TestBed.inject(HttpTestingController).verify();
  });

  function open() {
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
    return { fixture, http, ref, root, button };
  }

  it('only sends one explicitly confirmed paragraph with reviewed settings', async () => {
    const { fixture, http, ref, root, button } = open();
    http.expectOne(voices).flush(data);
    await fixture.whenStable();
    fixture.detectChanges();
    expect(root.textContent).not.toContain('image model');
    expect(root.textContent).toContain('wrong paragraph');
    expect(root.textContent).toContain('For a different paragraph');
    expect(button('Preview')).toBeUndefined();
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
    await vi.waitFor(() => http.expectOne(voices).flush(data));
    await fixture.whenStable();
  });

  it('keeps requests manageable even when the last paragraph is removed', async () => {
    const { fixture, http, ref, button } = open();
    http.expectOne(voices).flush(data);
    ref.setInput('text', '');
    await fixture.whenStable();
    fixture.detectChanges();
    expect(button('Review paragraph')).toBeUndefined();
    expect(button('Preview')).toBeUndefined();
    expect(button('Reject')).toBeDefined();
  });

  it('polls older paragraphs and lets the creator cancel or reject them without inserting them', async () => {
    const { fixture, http, ref, button } = open();
    const pending = { ...earlier, state: 'running' };
    const checking = { ...earlier, id: 'checking', state: 'checking' };
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    http.expectOne(voices).flush({ voice: offer, jobs: [pending, checking] });
    await vi.advanceTimersByTimeAsync(0);
    ref.setInput('text', 'After editing');
    fixture.detectChanges();
    await vi.advanceTimersByTimeAsync(4000);
    http.expectOne(voices).flush({ voice: offer, jobs: [earlier, checking] });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(button('Preview')).toBeUndefined();
    button('Cancel')!.click();
    http.expectOne(endpoint + '/checking/cancel').flush({ state: 'canceled' });
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne(voices).flush(data);
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    button('Reject')!.click();
    http.expectOne(endpoint + '/earlier/cancel').flush({ state: 'rejected' });
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne(voices).flush({ voice: offer, jobs: [] });
    await vi.advanceTimersByTimeAsync(8000);
    http.expectNone(voices);
  });

  it('discards a late acceptance after editing and only reuses the take for the original text', async () => {
    const job = {
      ...earlier,
      transcriptSha256: await sha256(new Blob(['Before editing'])),
    };
    const accepted = { ...job, state: 'accepted' };
    const create = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:take');
    const revoke = vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    const { fixture, http, ref, button } = open();
    const insert = vi.fn();
    fixture.componentInstance.accepted.subscribe(insert);
    http.expectOne(voices).flush({ voice: offer, jobs: [job] });
    const usePreview = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
      button('Preview')!.click();
      http.expectOne(endpoint + '/earlier/result').flush(new Blob(['clip'], { type: 'audio/wav' }));
      await fixture.whenStable();
      fixture.detectChanges();
      button('Use this take')!.click();
    };
    await usePreview();
    const decision = http.expectOne(endpoint + '/earlier/accept');
    ref.setInput('text', 'After editing');
    fixture.detectChanges();
    expect(revoke).toHaveBeenCalledWith('blob:take');
    decision.flush(accepted);
    await vi.waitFor(() => http.expectOne(voices).flush({ voice: offer, jobs: [accepted] }));
    await fixture.whenStable();
    fixture.detectChanges();
    expect(insert).not.toHaveBeenCalled();
    expect(button('Preview')).toBeUndefined();
    expect(button('Use this take')).toBeUndefined();

    ref.setInput('text', 'Before editing');
    fixture.detectChanges();
    await usePreview();
    await vi.waitFor(() => http.expectOne(voices).flush({ voice: offer, jobs: [accepted] }));
    expect(create).toHaveBeenCalledTimes(2);
    expect(insert).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ evidence: accepted }));
  });

  it('ignores a late poll after switching to the next page and resets the page on a scope change', async () => {
    const { fixture, http, ref, root, button } = open();
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const first = { voice: offer, jobs: [{ ...earlier, state: 'reserved' }], hasMore: true };
    http.expectOne(voices).flush(first);
    await vi.advanceTimersByTimeAsync(4000);
    const poll = http.expectOne(voices);
    fixture.detectChanges();
    button('Next jobs')!.click();
    http.expectOne(endpoint + '?scope=voice&page=2').flush({ voice: offer, jobs: [] });
    poll.flush(first);
    await vi.advanceTimersByTimeAsync(4000);
    fixture.detectChanges();
    expect(root.textContent).toContain('Page 2');
    expect(button('Cancel')).toBeUndefined();
    http.expectNone(voices);

    ref.setInput('mode', 'audio');
    fixture.detectChanges();
    http.expectOne(endpoint + '?scope=audio&page=1').flush({ audio: offer, jobs: [] });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(button('Review request')).toBeDefined();
  });
});
