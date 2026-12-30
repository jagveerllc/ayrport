import { TestBed } from '@angular/core/testing';
import { afterEach, expect, it, vi } from 'vitest';
import { Recorder } from './recorder';

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

it('accepts one local take only from the current recording window and closes it on exit', () => {
  vi.stubGlobal('isSecureContext', true);
  const child = { closed: false, close: vi.fn() } as unknown as Window;
  const open = vi.spyOn(window, 'open').mockReturnValue(child);
  const fixture = TestBed.createComponent(Recorder);
  const accepted = vi.fn();
  fixture.componentInstance.recorded.subscribe(accepted);
  fixture.detectChanges();
  const click = () => fixture.nativeElement.querySelector('button').click();
  click();
  const nonce = String(open.mock.calls[0][0]).split('#')[1];
  const file = new File(['audio'], 'take.webm', { type: 'audio/webm;codecs=opus' });
  const send = (source: Window, origin: string, token = nonce) =>
    window.dispatchEvent(
      new MessageEvent('message', { origin, source, data: { file, nonce: token } })
    );
  send(window, location.origin);
  send(child, 'https://example.org');
  send(child, location.origin, 'other');
  expect(accepted).not.toHaveBeenCalled();
  send(child, location.origin);
  send(child, location.origin);
  expect(accepted).toHaveBeenCalledExactlyOnceWith(file);
  click();
  fixture.destroy();
  expect(child.close).toHaveBeenCalledTimes(2);
});
