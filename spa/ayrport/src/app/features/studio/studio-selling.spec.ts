import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { StudioSelling, priceCents } from './studio-selling';

const url = '/api/games/title/listing';
const item = {
  id: 'title',
  kind: 'poem',
  title: 'Stars',
  isPublished: false,
  audience: 'Public',
  activeReleaseId: 'release',
};
const policy = {
  revision: 4,
  minimumCents: 99,
  maximumCents: 19999,
  basisPoints: 1000,
  holdDays: 14,
  payoutCents: 2500,
  refundDays: 14,
};
const offer = {
  kind: 'sale',
  state: 'new',
  label: 'Stars',
  version: 'release',
  revision: 0,
  amount: 0,
  policy,
};

beforeEach(() => {
  TestBed.configureTestingModule({
    providers: [
      provideTestInstance(),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideStubAuth(new StubAuthProvider().signIn()),
    ],
  });
});

function setup(extra: object = {}) {
  const fixture = TestBed.createComponent(StudioSelling);
  fixture.componentRef.setInput('item', { ...item, ...extra });
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const page: HTMLElement = fixture.nativeElement;
  const show = (data: object, kind = 'sale') => {
    const status = http.expectOne(url + '/status');
    expect(status.request.body).toEqual({ kind });
    status.flush({ ...offer, ...data, kind });
    fixture.detectChanges();
  };
  const button = (text: string) =>
    [...page.querySelectorAll('button')].find((b) => b.textContent.trim() === text)!;
  const price = (value: string) => {
    const input = page.querySelector('input')!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  return { fixture, page, http, show, button, price };
}

afterEach(() => TestBed.inject(HttpTestingController).verify());

it('accepts integer cents within the reviewed range only', () => {
  expect(['.99', '1,5', '199.99'].map((value) => priceCents(value, policy))).toEqual([
    99, 150, 19999,
  ]);
  for (const value of ['', '0.98', '1e2', '9.999', '200', '-5', '1 00'])
    expect(priceCents(value, policy)).toBeNull();
  expect(priceCents('9999.99', { ...policy, maximumCents: 999999 })).toBe(999999);
  expect(priceCents('1', { ...policy, minimumCents: 120 })).toBeNull();
});

it('shows fees before submitting an unpublished poem with its release and revision', () => {
  const { fixture, show, price, page, http, button } = setup();
  show({});
  expect(page.textContent).toContain('shorter excerpt');
  price('0.98');
  expect(button('Submit for review').disabled).toBe(true);
  price('1.05');
  expect(page.textContent).toContain('$0.11');
  expect(page.textContent).toContain('$0.94');
  button('Submit for review').click();
  button('Submit for review').click();
  const submit = http.expectOne(url);
  expect(submit.request.body).toEqual({
    kind: 'sale',
    action: 'submit',
    policyRevision: 4,
    amount: 105,
    revision: 0,
    version: 'release',
  });
  submit.flush({ ...offer, revision: 1, state: 'pending', amount: 105, saleBound: true });
  fixture.detectChanges();
  expect(page.textContent).toContain('In review');
  expect(page.textContent).toContain('requires a license');
  expect(page.querySelector('input')).toBeNull();
});

it('only publishes an approved current release, updates the price, then pauses sales', () => {
  const { fixture, show, price, http, button } = setup({ isPublished: true });
  show({ revision: 2, state: 'approved', amount: 350 });
  button('Publish offer').click();
  const publish = http.expectOne(url);
  expect(publish.request.body).toEqual({
    kind: 'sale',
    action: 'publish',
    policyRevision: 4,
    version: 'release',
    revision: 2,
  });
  publish.flush({ ...offer, revision: 3, state: 'active', amount: 350, saleBound: true });
  fixture.detectChanges();
  price('5');
  button('Update price').click();
  const reprice = http.expectOne(url);
  expect(reprice.request.body).toEqual({
    kind: 'sale',
    action: 'price',
    policyRevision: 4,
    version: 'release',
    revision: 3,
    amount: 500,
  });
  reprice.flush({ ...offer, revision: 4, state: 'active', amount: 500, saleBound: true });
  fixture.detectChanges();
  button('Pause sales').click();
  const pause = http.expectOne(url);
  expect(pause.request.body).toEqual({
    kind: 'sale',
    action: 'pause',
    version: 'release',
    revision: 4,
  });
  pause.flush(null, { status: 409, statusText: 'Conflict' });
  fixture.detectChanges();
  expect(button('Pause sales')).toBeUndefined();
  button('Refresh').click();
  fixture.detectChanges();
  show({ revision: 5, version: 'older', state: 'approved', amount: 500 });
  expect(button('Publish offer')).toBeUndefined();
  expect(button('Submit for review')).toBeDefined();
});

it('blocks a missing music sample while keeping tips independent', () => {
  const { fixture, show, price, page, http, button } = setup({ kind: 'track' });
  show({ sampleIssue: 'Select a clip first.' });
  expect(page.textContent).toContain('Select a clip first.');
  expect(page.querySelector('input')).toBeNull();
  button('Optional tip').click();
  fixture.detectChanges();
  show({}, 'tip');
  price('5.99');
  button('Submit for review').click();
  const submit = http.expectOne(url);
  expect(submit.request.body).toEqual({
    kind: 'tip',
    action: 'submit',
    policyRevision: 4,
    revision: 0,
    amount: 599,
    version: 'release',
  });
  submit.flush({ ...offer, kind: 'tip', revision: 1, state: 'pending', amount: 599 });
  fixture.detectChanges();
  expect(page.textContent).toContain('Tips never change access');
});

it('submits a separate replacement without publishing or activating it during review', () => {
  const { fixture, page, http, show, button } = setup({ isPublished: true, saleBound: true });
  fixture.componentRef.setInput('releases', [{ id: 'release' }, { id: 'revised' }]);
  show({ revision: 3, state: 'active', amount: 350 });
  const choice = page.querySelector('select')!;
  choice.value = 'revised';
  choice.dispatchEvent(new Event('change'));
  fixture.detectChanges();
  const status = http.expectOne(url + '/status');
  expect(status.request.body).toEqual({ kind: 'sale', replacement: 'revised' });
  status.flush({ ...offer, revision: 3, state: 'active', amount: 350 });
  fixture.detectChanges();
  button('Submit for review').click();
  const submit = http.expectOne(url);
  expect(submit.request.body).toMatchObject({
    version: 'release',
    replacement: 'revised',
    action: 'submit',
    policyRevision: 4,
    amount: 350,
  });
  submit.flush({ ...offer, version: 'revised', state: 'pending', revision: 4, amount: 350 });
  fixture.detectChanges();
  expect(page.textContent).toContain('In review');
  expect(page.textContent).not.toContain('Publish offer');
  button('Refresh').click();
  fixture.detectChanges();
  http
    .expectOne(url + '/status')
    .flush({ ...offer, version: 'revised', state: 'approved', revision: 5, amount: 350 });
  fixture.detectChanges();
  expect(page.textContent).toContain('Activate this release');
  expect(page.textContent).not.toContain('Publish offer');
});

it('can request review after retention removed the active release without activating the replacement', () => {
  const { fixture, page, http, button } = setup({ activeReleaseId: null, saleBound: true });
  fixture.componentRef.setInput('releases', [{ id: 'restored' }]);
  fixture.detectChanges();
  const choice = page.querySelector('select')!;
  choice.value = 'restored';
  choice.dispatchEvent(new Event('change'));
  fixture.detectChanges();
  const status = http.expectOne(url + '/status');
  expect(status.request.body).toEqual({ kind: 'sale', replacement: 'restored' });
  status.flush({ ...offer, revision: 3, state: 'paused', amount: 350 });
  fixture.detectChanges();
  button('Submit for review').click();
  const submit = http.expectOne(url);
  expect(submit.request.body).toMatchObject({
    version: null,
    replacement: 'restored',
    action: 'submit',
    policyRevision: 4,
    amount: 350,
  });
  submit.flush({ ...offer, version: 'restored', state: 'pending', revision: 4, amount: 350 });
  fixture.detectChanges();
  expect(page.textContent).toContain('In review');
  expect(page.textContent).not.toContain('Publish offer');
});

it('lets another owner send an update for review and pause, not price or publish the offer', () => {
  const { fixture, show, page, http, button } = setup({ isPublished: true });
  show({ revision: 2, state: 'approved', amount: 350, shared: true });
  expect(page.textContent).toContain('Another owner of this workspace sells this title');
  expect(button('Publish offer')).toBeUndefined();
  expect(page.querySelector('input')).toBeNull();
  button('Refresh').click();
  fixture.detectChanges();
  show({ revision: 2, state: 'active', amount: 350, shared: true, version: 'older' });
  expect(page.querySelector('input')!.readOnly).toBe(true);
  expect(button('Pause sales')).toBeDefined();
  button('Submit for review').click();
  const submit = http.expectOne(url);
  expect(submit.request.body).toMatchObject({ action: 'submit', amount: 350, revision: 2 });
  submit.flush({ ...offer, revision: 3, state: 'pending', amount: 350, shared: true });
});
