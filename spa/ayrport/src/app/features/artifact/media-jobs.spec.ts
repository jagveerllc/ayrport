import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { describe, it, expect, vi } from 'vitest';
import { ArtifactMediaJobs } from './media-jobs';
import type { ArtifactProject } from './project';

const digest = '8f8cbb7dcf46e0bc7d53265749a6c17d116093a6ba95e442764060c76fd4a86c';
const path = 'assets/image-' + digest.slice(0, 12) + '.png';

const offer = {
  enabled: true,
  model: 'Studio model',
  disclosure: 'Terms',
  notice: 'abc',
  maxCostMicros: 12345,
};
const job = {
  id: 'asset',
  operation: 'image',
  state: 'ready',
  model: offer.model,
  notice: offer.notice,
};
const endpoint = '/test/media-jobs';
const page = {
  capability: offer,
  audio: { ...offer, enabled: false },
  voice: { ...offer, voices: ['A', 'B'], languages: ['en'] },
  jobs: [job],
};
const image = new Blob(['png'], { type: 'image/png' });

async function setup(enabled = true, initial: 'ok' | 'offline' | 'busy' = 'ok') {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(ArtifactMediaJobs);
  const root = fixture.nativeElement as HTMLElement;
  const project = signal<ArtifactProject>({
    files: [
      { path: 'index.html', text: '<h1>hi</h1>' },
      { path: 'notes.md', text: 'Hello\r\nWorld' },
    ],
  });
  const session = {
    base: '/test',
    project,
    draft: { state: signal('saved') },
    expired: signal(false),
    edit: vi.fn(),
    write: vi.fn(),
  };
  fixture.componentRef.setInput('session', session);
  fixture.componentRef.setInput('disabled', initial === 'busy');
  fixture.detectChanges();
  const off = { enabled: false };
  if (initial === 'offline')
    http.expectOne(endpoint + '?page=1').flush(null, { status: 503, statusText: 'Unavailable' });
  else if (initial === 'ok')
    http
      .expectOne(endpoint + '?page=1')
      .flush(enabled ? page : { capability: off, audio: off, voice: off, jobs: [] });
  const tick = async () => {
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    fixture.detectChanges();
  };
  await tick();
  const button = (name: string) =>
    Array.from(root.querySelectorAll('button')).find((b) => b.textContent?.trim() === name)!;
  const prompt = async (text: string) => {
    const input = root.querySelector('textarea')!;
    input.value = text;
    input.dispatchEvent(new Event('input'));
    await tick();
  };
  const consent = () => root.querySelector<HTMLInputElement>('input[type=checkbox]')!;
  const review = async () => {
    Object.defineProperty(URL, 'createObjectURL', {
      value: vi.fn(() => 'blob:test'),
      configurable: true,
      writable: true,
    });
    Object.defineProperty(URL, 'revokeObjectURL', {
      value: vi.fn(),
      configurable: true,
      writable: true,
    });
    button('Review asset').click();
    http.expectOne(endpoint + '/asset/result').flush(image);
    await vi.waitFor(async () => {
      await tick();
      expect(button('Add to shared draft')).toBeDefined();
    });
  };
  return { http, root, tick, button, prompt, consent, review, session, fixture };
}

describe('Generated assets', () => {
  it.each(['offline', 'busy'] as const)('allows a retry when opened while %s', async (initial) => {
    const { http, root, button, fixture, tick } = await setup(true, initial);
    if (initial === 'offline') expect(root.querySelector('[role="alert"]')).not.toBeNull();
    fixture.componentRef.setInput('disabled', false);
    await tick();
    button('Refresh jobs').click();
    http.expectOne(endpoint + '?page=1').flush(page);
    await tick();
    expect(button('Review asset')).toBeDefined();
    http.verify();
  });
  it('keeps manual editing free of provider controls by default', async () => {
    const { http, root } = await setup(false);
    expect(root.querySelector('button')).toBeNull();
    http.verify();
  });
  it('requires renewed consent after edits and sends only the selected saved line for narration', async () => {
    const { http, root, tick, button, prompt, consent } = await setup();
    expect(root.textContent).toContain('0.012345');
    await prompt('Blue sky');
    consent().click();
    await tick();
    await prompt('Clouds');
    expect(consent().checked).toBe(false);
    button('Narration').click();
    await tick();
    await prompt('Unavailable');
    expect(consent().disabled).toBe(true);
    await prompt('World');
    consent().click();
    await tick();
    const voice = root.querySelector('select')!;
    voice.value = 'B';
    voice.dispatchEvent(new Event('change'));
    await tick();
    expect(consent().checked).toBe(false);
    consent().click();
    await tick();
    button('Request asset').click();
    const request = http.expectOne(endpoint);
    expect(request.request.body).toEqual({
      requestId: expect.any(String),
      operation: 'voice',
      voice: 'B',
      language: 'en',
      pace: 1,
      prompt: 'World',
      approved: true,
      rights: true,
      notice: 'abc',
    });
    request.flush({}, { status: 429, statusText: 'Unavailable' });
    await tick();
    expect(consent().checked).toBe(false);
    expect(root.textContent).toContain('Allowance unavailable');
    http.verify();
  });
  it('requires explicit acceptance and verifies the result again before inserting', async () => {
    const { http, root, tick, button, review, session } = await setup();
    await review();
    expect(session.edit).not.toHaveBeenCalled();
    button('Add to shared draft').click();
    http.expectOne(endpoint + '/asset/accept').flush({ ...job, state: 'accepted' });
    await tick();
    http.expectOne(endpoint + '/asset/result').flush(image);
    await vi.waitFor(() => expect(session.edit).toHaveBeenCalledTimes(1));
    await tick();
    expect(root.textContent).toContain('Added ' + path + ' locally');
    // LIST-13: the file says that a model made it.
    const [change] = session.write.mock.calls[0];
    expect(change({})).toEqual({
      files: [{ path, digitalSourceType: 'trainedAlgorithmicMedia' }],
    });
    expect(session.edit).toHaveBeenCalledWith({
      project: {
        ...session.project(),
        files: [...session.project().files, { path, sha256: digest }],
      },
      attachments: new Map([[digest, image]]),
    });
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:test');
    http.verify();
  });
  it('does not overwrite an existing file or insert a changed candidate', async () => {
    const { http, tick, button, review, session } = await setup();
    const original = session.project();
    session.project.set({
      ...original,
      files: [...original.files, { path, sha256: 'c'.repeat(64) }],
    });
    await review();
    button('Add to shared draft').click();
    await tick();
    http.expectNone(endpoint + '/asset/accept');
    session.project.set(original);
    button('Add to shared draft').click();
    http.expectOne(endpoint + '/asset/accept').flush({ ...job, state: 'accepted' });
    await tick();
    http.expectOne(endpoint + '/asset/result').flush(new Blob(['changed'], { type: 'image/png' }));
    await vi.waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:test'));
    expect(session.edit).not.toHaveBeenCalled();
    http.verify();
  });
  it('cancels pending review and releases previews when leaving the editor', async () => {
    const { http, button, review, session, fixture } = await setup();
    await review();
    button('Add to shared draft').click();
    const approval = http.expectOne(endpoint + '/asset/accept');
    fixture.destroy();
    expect(approval.cancelled).toBe(true);
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:test');
    expect(session.edit).not.toHaveBeenCalled();
    http.verify();
  });
});
