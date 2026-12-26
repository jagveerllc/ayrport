import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideTestApp } from '@jagveerllc/platform/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { PlayerName, PlayerNameCardComponent } from './player-name-card';

const URL = '/api/me/player-name';

describe('PlayerNameCardComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  async function render(record: PlayerName) {
    TestBed.configureTestingModule({
      imports: [PlayerNameCardComponent],
      providers: [provideTestApp()],
    });
    const fixture = TestBed.createComponent(PlayerNameCardComponent);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    http.expectOne(URL).flush(record);
    const settle = async () => {
      await fixture.whenStable();
      fixture.detectChanges();
    };
    await settle();
    const element = fixture.nativeElement as HTMLElement;
    const toggle = () => element.querySelector<HTMLInputElement>('[role=switch]')!;
    return { http, element, settle, toggle };
  }

  it('shows the name in games and hides it again', async () => {
    const { http, element, settle, toggle } = await render({ shown: false, name: null });
    expect(toggle().checked).toBe(false);
    expect(element.textContent).not.toContain('Players see');

    toggle().click();
    const on = http.expectOne({ method: 'PUT', url: URL });
    expect(on.request.body).toEqual({ shown: true });
    // Nothing changes before the server says so, and a second press sends nothing.
    toggle().click();
    expect(toggle().checked).toBe(false);
    on.flush({ shown: true, name: 'ada' });
    await settle();
    expect(toggle().checked).toBe(true);
    expect(element.textContent).toContain('Players see @ada.');

    toggle().click();
    const off = http.expectOne({ method: 'PUT', url: URL });
    expect(off.request.body).toEqual({ shown: false });
    off.flush({ shown: false, name: null });
    await settle();
    expect(toggle().checked).toBe(false);
  });

  it('stays off when the server refuses', async () => {
    const { http, settle, toggle } = await render({ shown: false, name: null });
    toggle().click();
    http
      .expectOne({ method: 'PUT', url: URL })
      .flush(
        { type: 'handle-needed', detail: 'Choose a handle first.' },
        { status: 409, statusText: 'Conflict' }
      );
    await settle();
    expect(toggle().checked).toBe(false);
    expect(toggle().getAttribute('aria-disabled')).toBeNull();
  });
});
