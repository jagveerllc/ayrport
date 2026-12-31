import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '@jagveerllc/platform/auth';
import { NameForWork } from './name-for-works';
import type { WorkView } from './work-view';

const pageOf = (uses: string[], signedIn = true) => {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: AuthService, useValue: { isAuthenticated: () => signedIn } },
    ],
  });
  const fixture = TestBed.createComponent(NameForWork);
  fixture.componentRef.setInput('work', {
    id: 'orbit',
    showsName: null,
    file: { uses },
  } as unknown as WorkView);
  fixture.detectChanges();
  return (fixture.nativeElement as HTMLElement).querySelector<HTMLInputElement>('input');
};

it('offers to show the name in a work that asks for it or has a scoreboard', () => {
  expect(pageOf(['saves', 'person'])).not.toBeNull();
  TestBed.resetTestingModule();
  const box = pageOf(['saves', 'scores'])!;
  box.click();
  const sent = TestBed.inject(HttpTestingController).expectOne('/api/works/orbit/name');
  expect(sent.request.body).toEqual({ shown: true });
});

it('offers nothing where the name is of no use, or to a visitor', () => {
  expect(pageOf(['saves'])).toBeNull();
  TestBed.resetTestingModule();
  expect(pageOf(['scores'], false)).toBeNull();
});
