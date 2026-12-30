import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { provideStubAuth, StubAuthProvider } from '@jagveerllc/platform/testing';
import { provideTestInstance } from '@/core/instance.testing';
import { provideTestWorkspaces } from '@/core/workspaces/workspace.testing';
import { StudioSale, StudioSaleComponent, priceCents, priceText, type Offer } from './studio-sale';

const url = '/api/games/title/listing';
const item = {
  id: 'title',
  kind: 'game',
  paid: true,
  price: 300,
  activeReleaseId: 'release',
};
const offer: Offer = {
  policy: {
    basisPoints: 1000,
    minimumCents: 99,
    maximumCents: 19999,
    payoutCents: 2500,
    holdDays: 14,
  },
  state: 'active',
  version: 'release',
  approved: 'release',
  seller: 'ready',
};

describe('The sale of a title', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        StudioSale,
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTestInstance(),
        provideTestWorkspaces(),
        provideStubAuth(new StubAuthProvider().signIn()),
      ],
    });
  });
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  function render(answer: Partial<Offer> = {}, title: Partial<typeof item> = {}) {
    const fixture = TestBed.createComponent(StudioSaleComponent);
    const activated: string[] = [];
    fixture.componentRef.setInput('item', { ...item, ...title });
    fixture.componentInstance.activate.subscribe((version) => activated.push(version));
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(StudioSale).load('title');
    http.expectOne({ method: 'GET', url }).flush({ ...offer, ...answer });
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    const button = () => page.querySelector('button');
    const act = () => {
      button()!.click();
      fixture.detectChanges();
      return http.expectOne({ method: 'POST', url });
    };
    return { fixture, page, button, act, activated };
  }

  it('says that it is on sale, and stops and starts it again', () => {
    const { fixture, page, button, act } = render();
    expect(page.textContent).toContain('On sale for $3.00');
    const stop = act();
    expect(stop.request.body).toEqual({ action: 'pause' });
    expect(button()!.disabled).toBe(true);
    stop.flush({ ...offer, state: 'paused' });
    fixture.detectChanges();
    expect(page.textContent).toContain('People who bought it keep it.');
    expect(button()!.textContent).toContain('Put it on sale');
    const start = act();
    expect(start.request.body).toEqual({ action: 'offer' });
    start.flush(offer);
    fixture.detectChanges();
    expect(page.textContent).toContain('On sale for $3.00');
  });

  it('leaves nothing to do while it is in review', () => {
    const { page, button } = render({ state: 'pending', approved: null });
    expect(page.textContent).toContain('The sale starts by itself once it is approved');
    expect(page.textContent).toContain('nobody can open the full artifact');
    expect(button()).toBeNull();
  });

  it('tells what the reviewer wants changed', () => {
    const { page, act } = render({ state: 'rejected', reason: 'Name the translator.' });
    expect(page.textContent).toContain('Name the translator.');
    act().flush({ ...offer, state: 'pending' });
  });

  it('waits for the free part that it misses', () => {
    const { page, button } = render({ state: 'new', sampleIssue: 'Add an excerpt.' });
    expect(page.textContent).toContain('Add an excerpt.');
    expect(button()!.disabled).toBe(true);
  });

  it('publishes a new version of what is on sale once that is approved', () => {
    const waiting = render({ state: 'pending', version: 'second' });
    expect(waiting.page.textContent).toContain('Your new version is being checked');
    const { button, activated } = render({ version: 'second', approved: 'second' });
    expect(button()!.textContent).toContain('Publish the new version');
    button()!.click();
    expect(activated).toEqual(['second']);
  });

  it('doesn’t say that a title is on sale before its seller can be paid, and looks again when they come back', () => {
    const { fixture, page, button } = render({ seller: 'payouts' });
    expect(page.textContent).toContain('Approved, but not on sale yet');
    const steps = [...page.querySelectorAll('li')];
    expect(steps.map((step) => step.querySelector('.sr-only') !== null)).toEqual([
      true,
      true,
      false,
    ]);
    const now = page.querySelector('[aria-current="step"]')!;
    expect(now).toBe(steps[2]);
    expect(now.querySelector('a')!.textContent).toContain('Go to your payouts');
    expect(button()).toBeNull();
    window.dispatchEvent(new Event('focus'));
    TestBed.inject(HttpTestingController).expectOne({ method: 'GET', url }).flush(offer);
    fixture.detectChanges();
    expect(page.textContent).toContain('On sale for $3.00');
    expect(page.querySelector('li')).toBeNull();
    window.dispatchEvent(new Event('focus'));
  });

  it('says what keeps a seller from publishing with a price, and shows the first step for it', () => {
    const { page } = render({ seller: 'attention' });
    const store = TestBed.inject(StudioSale);
    expect(store.blocks()).toContain('Check your seller application');
    const now = page.querySelector('[aria-current="step"]')!;
    expect(now.textContent).toContain('needs your attention');
    expect(page.querySelectorAll('li .sr-only').length).toBe(0);
  });

  it('is about the tip of a free title', () => {
    const { page, act } = render({ version: 'older' }, { paid: false, price: 200 });
    expect(page.textContent).toContain('Tips of $2.00 are on');
    expect(page.textContent).toContain('stays free for everyone');
    act().flush({ ...offer, state: 'paused' });
  });

  it('says when it can’t be read, and tries again', () => {
    const fixture = TestBed.createComponent(StudioSaleComponent);
    fixture.componentRef.setInput('item', item);
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(StudioSale).load('title');
    http.expectOne(url).flush(null, { status: 503, statusText: 'Unavailable' });
    fixture.detectChanges();
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector('[role="alert"]')).toBeTruthy();
    page.querySelector('button')!.click();
    http.expectOne(url).flush(offer);
    fixture.detectChanges();
    expect(page.querySelector('[role="alert"]')).toBeNull();
    expect(page.textContent).toContain('On sale');
  });

  it('reads a price as people type it', () => {
    expect(priceCents('3')).toBe(300);
    expect(priceCents(' 3.5 ')).toBe(350);
    expect(priceCents('0,99')).toBe(99);
    for (const wrong of ['', '.', '0', '-1', '1.234', '$3', '12345'])
      expect(priceCents(wrong)).toBeNull();
    expect(priceCents('0.98', offer.policy)).toBeNull();
    expect(priceCents('200', offer.policy)).toBeNull();
    expect(priceText(300)).toBe('3.00');
    expect(priceText(0)).toBe('');
  });
});
