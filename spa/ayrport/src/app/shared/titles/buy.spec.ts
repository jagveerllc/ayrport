import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { AuthService } from '@jagveerllc/platform/auth';
import { provideTestApp, StubAuthProvider } from '@jagveerllc/platform/testing';
import { Buy, type Offer, type Purchase, priceLine } from './buy';

const sale: Offer = { label: 'Waves', kind: 'sale', amount: 500, currency: 'usd' };
const monthly: Offer = {
  label: 'All of our games',
  kind: 'monthly',
  amount: 1200,
  currency: 'jpy',
};

function show(offers: Offer[], signedIn: boolean, until?: string, query = '') {
  TestBed.configureTestingModule({
    providers: [
      provideTestApp({
        auth: signedIn ? new StubAuthProvider().signIn() : new StubAuthProvider(),
      }),
    ],
  });
  const fixture = TestBed.createComponent(Buy);
  const purchase: Purchase = {
    url: 'https://account.example.com/marketplace?resource=waves' + query,
    offers,
  };
  fixture.componentRef.setInput('purchase', purchase);
  fixture.componentRef.setInput('until', until);
  fixture.detectChanges();
  const element = fixture.nativeElement as HTMLElement;
  return {
    prices: [...element.querySelectorAll('li')].map((li) =>
      li.textContent!.replace(/\s+/g, ' ').trim()
    ),
    action: element.querySelector<HTMLElement>('[data-testid="buy"]'),
    text: element.textContent,
  };
}

describe('Buy', () => {
  it('names one price, or each way to buy with its own', () => {
    expect(show([sale], true).prices).toEqual(['$5.00 before tax']);
    TestBed.resetTestingModule();
    expect(show([sale, monthly], true).prices).toEqual([
      'Waves $5.00 before tax',
      'All of our games ¥1,200 per month before tax',
    ]);
  });

  it('leads to the account center, and to signing in first', () => {
    const { action } = show([sale], true);
    expect(action!.textContent!.trim()).toBe('Buy');
    expect(action!.getAttribute('href')).toContain(
      'https://account.example.com/marketplace?resource=waves'
    );
    TestBed.resetTestingModule();
    const guest = show([sale], false);
    const login = vi.spyOn(TestBed.inject(AuthService), 'login').mockResolvedValue(undefined);
    expect(guest.action!.textContent!.trim()).toBe('Sign in to buy');
    guest.action!.click();
    expect(login).toHaveBeenCalled();
  });

  it('still leads there without a price, and not while it couldn’t be opened', () => {
    expect(show([], true).action!.textContent!.trim()).toBe('View purchase options');
    TestBed.resetTestingModule();
    const paused = show([sale], true, '2027-01-01T00:00:00Z');
    expect(paused.action).toBeNull();
    expect(paused.text).toContain('until January 1');
  });

  it('shows a seller the price of their own title and their settings, not a button to buy it', () => {
    const own = show([sale], true, undefined, '&view=sell');
    expect(own.prices).toEqual(['$5.00 before tax']);
    expect(own.action).toBeNull();
    expect(own.text).toContain('You sell this title');
    expect(own.text).toContain('Open seller settings');
    TestBed.resetTestingModule();
    expect(show([], true, undefined, '&view=sell').text).toContain('nobody can buy it right now');
  });

  it('has a line for lists', () => {
    expect([null, undefined].map(priceLine)).toEqual(['', '']);
    expect(priceLine({ url: '', offers: [monthly, sale] })).toBe('¥1,200 per month');
    expect(priceLine({ url: 'https://accounts.example/marketplace', offers: [] })).toBe('For sale');
    expect(priceLine({ url: '', offers: [] })).toBe('Not on sale');
  });
});
