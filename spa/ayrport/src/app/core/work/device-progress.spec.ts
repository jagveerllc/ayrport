import { TestBed } from '@angular/core/testing';
import { RequestError } from '@jagveerllc/ayrport-player/messages';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';
import { DeviceProgressStore, moveToAccount } from './device-progress';
import { testLaunch } from './work.testing';

const board = { id: 'points', order: 'highest' };

describe('a visitor’s progress', () => {
  let store: DeviceProgressStore;
  beforeEach(() => {
    vi.stubGlobal('indexedDB', new IDBFactory());
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    store = TestBed.inject(DeviceProgressStore);
  });
  afterEach(() => vi.unstubAllGlobals());

  const play = async () => (await store.services('w-1', testLaunch.contents))!;

  it('is offered with its saves, scores and achievements, until the person left it here', async () => {
    expect(await store.offer('w-1', 'member')).toBeNull();
    const { saves, settings, scores, achievements } = await play();
    await settings!.update({ volume: 0.5 });
    expect(await store.offer('w-1', 'member')).toBeNull();
    await saves!.save('main', { level: 3 }, null);
    await scores!.submit(board, 40);
    await achievements!.unlock('first');

    const progress = (await store.offer('w-1', 'member'))!;
    expect(progress).toMatchObject({
      saves: [{ slot: 'main', data: { level: 3 }, revision: 1 }],
      settings: { volume: 0.5 },
      scores: [{ board: 'points', score: 40 }],
      achievements: ['first'],
    });
    await store.leave('w-1', 'member', progress);
    expect(await store.offer('w-1', 'member')).toBeNull();
    expect(await store.offer('w-1', 'somebody')).not.toBeNull();
    await store.delete('w-1');
    expect(await store.offer('w-1', 'somebody')).toBeNull();
  });

  it('answers nothing where the browser keeps nothing', async () => {
    vi.stubGlobal('indexedDB', undefined);
    expect(await store.services('w-1', testLaunch.contents)).toBeNull();
  });

  it('moves into the place of the account’s saves', async () => {
    const calls: unknown[][] = [];
    const note =
      (name: string, answer: unknown = null) =>
      async (...given: unknown[]) => {
        calls.push([name, ...given]);
        if (answer instanceof Error) throw answer;
        return answer as never;
      };
    const progress = {
      savedAt: '',
      saves: [{ slot: 'main', data: 'here' }] as never,
      settings: { volume: 1 },
      scores: [{ board: 'gone', score: 4 }],
      achievements: ['first'],
    };
    const account = {
      saves: { list: note('list'), load: note('load'), save: note('save'), delete: note('delete') },
      settings: { load: note('settings'), update: note('update') },
      scores: {
        submit: note('submit', new RequestError('not-found', 'No such board.')),
        mine: note('mine'),
        top: note('top'),
      },
      achievements: { unlock: note('unlock'), list: note('achievements') },
    };
    await moveToAccount(progress, account, [
      { slot: 'main', revision: 7 },
      { slot: 'other', revision: 2 },
    ]);
    expect(calls).toEqual([
      ['save', 'main', 'here', 7],
      ['delete', 'other', 2],
      ['update', { volume: 1 }],
      ['submit', { id: 'gone', order: '' }, 4],
      ['unlock', 'first'],
    ]);
  });
});
