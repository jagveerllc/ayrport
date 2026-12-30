import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it } from 'vitest';
import { StudioDeleteGameComponent } from './studio-delete-game';

const base = '/api/workspaces/ws_1/games/g-1';

describe('StudioDeleteGameComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render() {
    TestBed.configureTestingModule({
      imports: [StudioDeleteGameComponent],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const fixture = TestBed.createComponent(StudioDeleteGameComponent);
    fixture.componentRef.setInput('base', base);
    fixture.componentRef.setInput('title', 'Mara’s Space Rocks');
    fixture.componentRef.setInput('kind', 'game');
    fixture.componentRef.setInput('slug', 'space-rocks');
    let deleted = 0;
    fixture.componentInstance.deleted.subscribe(() => deleted++);
    fixture.detectChanges();
    const element = fixture.nativeElement as HTMLElement;
    const type = (text: string) => {
      const input = element.querySelector<HTMLInputElement>('#delete-confirm')!;
      input.value = text;
      input.dispatchEvent(new Event('input'));
      fixture.detectChanges();
    };
    const button = () =>
      [...element.querySelectorAll('button')].find((b) => b.textContent?.includes('Delet'))!;
    return {
      fixture,
      element,
      type,
      button,
      http: TestBed.inject(HttpTestingController),
      deleted: () => deleted,
    };
  }

  it('deletes only once the title is typed, and announces it', async () => {
    const { fixture, type, button, http, deleted } = render();
    expect(button().disabled).toBe(true);
    type('space-rocks');
    expect(button().disabled).toBe(true);
    type(" mara's space  Rocks ");
    expect(button().disabled).toBe(false);

    button().click();
    const request = http.expectOne({ method: 'POST', url: `${base}/delete` });
    expect(request.request.body).toEqual({ confirm: 'space-rocks' });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();

    expect(deleted()).toBe(1);
  });

  it('warns that buyers of a sold title lose it', () => {
    const { fixture, element } = render();
    expect(element.textContent).not.toContain('bought');
    fixture.componentRef.setInput('sold', true);
    fixture.detectChanges();
    expect(element.textContent).toContain('People who bought it lose access too.');
  });

  it('explains a refusal and keeps the game', async () => {
    const { fixture, element, type, button, http, deleted } = render();
    type('Mara’s Space Rocks');
    button().click();
    http
      .expectOne(`${base}/delete`)
      .flush(
        { code: 'role-not-allowed', detail: 'Only an Owner or Admin can delete a title.' },
        { status: 403, statusText: 'Forbidden' }
      );
    await fixture.whenStable();
    fixture.detectChanges();

    expect(element.querySelector('[role="alert"]')?.textContent).toContain('Owner or Admin');
    expect(deleted()).toBe(0);
  });
});
