import { RequestError } from '@jagveerllc/ayrport-player/messages';
import { PlayerSaves } from './player-saves';

const stored = { slot: 'main', revision: 1, savedAt: '2026-12-20T10:00:00Z', savedBy: '1.0.0' };

function setup({ device = false } = {}) {
  const saves = new PlayerSaves();
  const service = {
    list: vi.fn().mockResolvedValue([]),
    load: vi.fn().mockResolvedValue(null),
    save: vi.fn().mockResolvedValue(stored),
    delete: vi.fn().mockResolvedValue(undefined),
  };
  return { saves, service, watched: saves.watch(service, { device }) };
}

describe('PlayerSaves', () => {
  it('says that progress is safe only once the account has it', async () => {
    const { saves, service, watched } = setup();
    expect(saves.status().label).toBe('Nothing saved yet');
    let confirm!: (saved: typeof stored) => void;
    service.save.mockReturnValue(new Promise((done) => (confirm = done)));
    const save = watched.save('main', { level: 2 }, null);
    expect(saves.status().label).toBe('Saving…');
    expect(saves.unconfirmed()).toBe(true);
    confirm(stored);
    expect(await save).toBe(stored);
    expect(saves.status()).toMatchObject({
      label: 'Saved to your account',
      savedAt: stored.savedAt,
    });
    expect(saves.unconfirmed()).toBe(false);
    expect(service.save).toHaveBeenCalledWith('main', { level: 2 }, null);
  });

  it.each([
    ['conflict', 'Save conflict'],
    ['full', 'No room left'],
    ['too-large', 'Save too large'],
    ['busy', 'Save delayed'],
    ['failed', 'Not saved'],
  ] as const)(
    'shows a save that failed with %s, and hands the work the same',
    async (code, label) => {
      const { saves, service, watched } = setup();
      const failure = new RequestError(code, 'No');
      service.save.mockRejectedValueOnce(failure);
      await expect(watched.save('main', 1, null)).rejects.toBe(failure);
      expect(saves.status()).toMatchObject({ label, warning: true });
      expect(saves.unsafe()).toBe(true);
      await watched.save('main', 1, null);
      expect(saves.unsafe()).toBe(false);
    }
  );

  it('keeps warning about a slot while another one is safe', async () => {
    const { saves, service, watched } = setup();
    service.save.mockRejectedValueOnce(new RequestError('busy', 'No'));
    await expect(watched.save('one', 1, null)).rejects.toThrow();
    await watched.save('two', 1, null);
    expect(saves.status().label).toBe('Save delayed');
    expect(saves.unsafe()).toBe(true);
  });

  it('counts progress that could not be read as at risk, until it is read', async () => {
    const { saves, service, watched } = setup();
    service.load.mockRejectedValueOnce(new RequestError('unavailable', 'No'));
    await expect(watched.load('main')).rejects.toThrow();
    expect(saves.status().label).toBe('Load failed');
    expect(saves.unsafe()).toBe(true);
    service.load.mockResolvedValue({ ...stored, data: 1 });
    await watched.load('main');
    expect(saves.status().label).toBe('Save found');
    expect(saves.unsafe()).toBe(false);
  });

  it('says when progress is only in this browser', async () => {
    const { saves, watched } = setup({ device: true });
    expect(saves.onDevice()).toBe(false);
    await watched.save('main', 1, null);
    expect(saves.onDevice()).toBe(true);
    expect(saves.status().detail).toContain('Anyone using this browser');
  });

  it('hears nothing of the play before', async () => {
    const { saves, service, watched } = setup();
    let fail!: (error: Error) => void;
    service.save.mockReturnValue(new Promise((_, no) => (fail = no)));
    const save = expect(watched.save('main', 1, null)).rejects.toThrow();
    saves.reset();
    fail(new RequestError('failed', 'No'));
    await save;
    expect(saves.status().label).toBe('Nothing saved yet');
    expect(saves.unconfirmed()).toBe(false);
  });
});
