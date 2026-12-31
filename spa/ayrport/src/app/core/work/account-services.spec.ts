import { HttpClient, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { accountServices, askAccount } from './account-services';

const url = '/api/works/w-1/services?release=r-1';

function setup(allowed = () => true) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  const ask = askAccount(TestBed.inject(HttpClient), { workId: 'w-1', releaseId: 'r-1' }, allowed);
  return { ask, account: accountServices(ask), http: TestBed.inject(HttpTestingController) };
}

describe('the account’s answers to a work', () => {
  it('asks in the words of the format', async () => {
    const { account, http } = setup();
    const saved = account.saves.save('main', { level: 2 }, 4);
    const { request } = http.expectOne(url);
    expect(request.body).toEqual({
      service: 'saves.save',
      with: { slot: 'main', data: { level: 2 }, revision: 4 },
    });
    expect(request.keepalive).toBe(true);
    http.verify();
    void saved;

    const top = account.scores.top({ id: 'points', order: 'highest' });
    const second = http.match(url).at(-1)!;
    expect(second.request.body).toEqual({ service: 'scores.top', with: { board: 'points' } });
    second.flush({ result: { entries: [{ rank: 1 }] } });
    expect(await top).toEqual([{ rank: 1 }]);
  });

  it('lets only a small request outlive the page', () => {
    const { account, http } = setup();
    void account.saves.save('main', 'x'.repeat(60_000), null);
    expect(http.expectOne(url).request.keepalive).toBe(false);
  });

  it.each([
    [409, { code: 'conflict' }, 'conflict'],
    [409, { code: 'full' }, 'full'],
    [413, {}, 'too-large'],
    [429, {}, 'busy'],
    [401, {}, 'unavailable'],
    [404, { code: 'work-not-found' }, 'unavailable'],
    [500, { code: 'made-up' }, 'failed'],
    [503, {}, 'failed'],
  ])('answers %s %o with %s', async (status, body, code) => {
    const { ask, http } = setup();
    const answer = ask('saves.list');
    http.expectOne(url).flush(body, { status, statusText: 'Refused' });
    await expect(answer).rejects.toMatchObject({ code });
  });

  it('asks nothing for somebody who signed out', async () => {
    const { ask, http } = setup(() => false);
    await expect(ask('saves.list')).rejects.toMatchObject({ code: 'unavailable' });
    http.expectNone(url);
  });
});
