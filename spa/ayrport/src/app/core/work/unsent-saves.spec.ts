import { RequestError, type Save } from '@jagveerllc/ayrport-player/messages';
import { IDBFactory, IDBKeyRange } from 'fake-indexeddb';

type Module = typeof import('./unsent-saves');

/** An account that can be out of reach. */
class Account {
  readonly slots = new Map<string, Save>();
  error?: RequestError;
  /** The answer to a save doesn't arrive, although it was stored. */
  silent = false;

  list = async () => [...this.slots.values()];
  load = async (slot: string) => this.slots.get(slot) ?? null;
  save = async (slot: string, data: unknown, revision: number | null) => {
    if (this.error) throw this.error;
    if ((this.slots.get(slot)?.revision ?? null) !== revision)
      throw new RequestError('conflict', 'Changed.');
    const save: Save = { slot, data, revision: (revision ?? 0) + 1, savedAt: '', savedBy: '1.0.0' };
    this.slots.set(slot, save);
    if (this.silent) throw new RequestError('failed', 'No answer.');
    return save;
  };
  delete = async (slot: string) => {
    this.slots.delete(slot);
  };
}

describe('saves that didn’t get through', () => {
  let unsent: Module;
  beforeEach(async () => {
    vi.stubGlobal('indexedDB', new IDBFactory());
    vi.stubGlobal('IDBKeyRange', IDBKeyRange);
    vi.resetModules();
    unsent = await import('./unsent-saves');
  });
  afterEach(() => vi.unstubAllGlobals());

  const failed = () => new RequestError('failed', 'No answer.');

  it('go to the account at the next start', async () => {
    const account = new Account();
    const first = unsent.withUnsent(account, 'member', 'w-1');
    await first.save('main', 'one', null);
    account.error = failed();
    await expect(first.save('main', 'two', 1)).rejects.toMatchObject({ code: 'failed' });

    account.error = undefined;
    const next = unsent.withUnsent(account, 'member', 'w-1');
    expect(await next.load('main')).toMatchObject({ data: 'two', revision: 2 });
    expect(account.slots.get('main')?.data).toBe('two');
  });

  it('never replace what another device saved since', async () => {
    const account = new Account();
    const first = unsent.withUnsent(account, 'member', 'w-1');
    await first.save('main', 'one', null);
    account.error = failed();
    await expect(first.save('main', 'here', 1)).rejects.toThrow();
    account.error = undefined;
    await account.save('main', 'there', 1);
    const next = unsent.withUnsent(account, 'member', 'w-1');
    expect(await next.load('main')).toMatchObject({ data: 'there', revision: 2 });
  });

  it('stay with the person they belong to', async () => {
    const account = new Account();
    const first = unsent.withUnsent(account, 'member', 'w-1');
    await first.save('main', 'one', null);
    account.error = failed();
    await expect(first.save('main', 'two', 1)).rejects.toThrow();
    account.error = undefined;
    const other = unsent.withUnsent(account, 'somebody', 'w-1');
    expect(await other.load('main')).toMatchObject({ data: 'one' });
  });

  it('are gone when the person deletes the progress', async () => {
    const account = new Account();
    const first = unsent.withUnsent(account, 'member', 'w-1');
    await first.save('main', 'one', null);
    account.error = failed();
    await expect(first.save('main', 'two', 1)).rejects.toThrow();
    account.error = undefined;
    await unsent.forgetUnsent('member', 'w-1');
    const next = unsent.withUnsent(account, 'member', 'w-1');
    expect(await next.load('main')).toMatchObject({ data: 'one' });
  });

  it('aren’t kept for a save that was refused', async () => {
    const account = new Account();
    const first = unsent.withUnsent(account, 'member', 'w-1');
    await first.save('main', 'one', null);
    account.error = new RequestError('too-large', 'Too large.');
    await expect(first.save('main', 'two', 1)).rejects.toThrow();
    account.error = undefined;
    const next = unsent.withUnsent(account, 'member', 'w-1');
    expect(await next.load('main')).toMatchObject({ data: 'one' });
  });
});
