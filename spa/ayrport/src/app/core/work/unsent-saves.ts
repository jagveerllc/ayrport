import type { SaveInfo, Services, Shelves } from '@jagveerllc/ayrport-player/messages';
import { RequestError, openShelves } from '@jagveerllc/ayrport-player/messages';

type Saves = NonNullable<Services['saves']>;

const DATABASE = 'ayrport.unsent';
const MAX_AGE = 7 * 24 * 60 * 60 * 1000;

interface Unsent {
  data: unknown;
  /** The stored save that this one goes on from. */
  revision: number;
}

const keyOf = (subject: string, workId = '') => `${subject}\n${workId}`;

/** The browser can take its time while a work starts. A save to the account never waits long for the copy of it here. */
const soon = <T>(job: Promise<T>): Promise<T | undefined> =>
  Promise.race([job, new Promise<undefined>((done) => setTimeout(done, 1500))]).catch(
    () => undefined
  );

let opened: Promise<Shelves> | undefined;
const shelves = () =>
  (opened ??= openShelves(DATABASE)).catch((error: unknown) => {
    // A later start may find what a private window or a full disk refuses now.
    opened = undefined;
    throw error;
  });

/**
 * The account's saves, with a copy in the browser of each one on its way. When there was no answer, as when the connection
 * went or the window was closed, the next start of the work sends it again, but only on top of the same save.
 */
export function withUnsent(saves: Saves, subject: string, workId: string): Saves {
  const shelf = async () =>
    (await shelves()).shelf(keyOf(subject, workId), {
      id: workId,
      version: '',
      title: '',
      language: '',
      creators: [],
    });
  const put = (slot: string, unsent: Unsent | undefined) =>
    soon(
      shelf().then((shelf) =>
        shelf.use(async (values) =>
          unsent ? values.set(`slot/${slot}`, unsent) : values.delete(`slot/${slot}`)
        )
      )
    );
  const get = (slot: string) =>
    soon(
      shelf().then((shelf) =>
        shelf.use(async (values) => (await values.get(`slot/${slot}`)) as Unsent | undefined)
      )
    );
  /** The slots that were looked at since the work started. What is here for them after that is of this start. */
  const checked = new Set<string>();

  const send = async (slot: string, data: unknown, revision: number | null): Promise<SaveInfo> => {
    // Without a revision, nobody could tell an empty slot from one that was emptied on purpose.
    if (revision !== null) await put(slot, { data, revision });
    try {
      const saved = await saves.save(slot, data, revision);
      if (revision !== null) void put(slot, undefined);
      return saved;
    } catch (error) {
      const open =
        error instanceof RequestError && ['failed', 'unavailable', 'busy'].includes(error.code);
      if (revision !== null && !open) void put(slot, undefined);
      throw error;
    }
  };

  return {
    list: () => saves.list(),
    load: async (slot) => {
      const stored = await saves.load(slot);
      if (checked.has(slot)) return stored;
      const unsent = await get(slot);
      if (unsent && unsent.revision === stored?.revision) {
        // Without an answer the work gets what is stored, and the copy stays for the next start.
        const sent = await send(slot, unsent.data, unsent.revision).catch(
          (error) => error as Error
        );
        checked.add(slot);
        return sent instanceof Error && (sent as RequestError).code !== 'conflict'
          ? stored
          : saves.load(slot);
      }
      checked.add(slot);
      if (unsent) await put(slot, undefined);
      return stored;
    },
    save: (slot, data, revision) => {
      checked.add(slot);
      return send(slot, data, revision);
    },
    delete: async (slot, revision) => {
      await saves.delete(slot, revision);
      checked.add(slot);
      await put(slot, undefined);
    },
  };
}

/** Takes away the copies for one work, or for all: after the person deleted what they go on from. */
export async function forgetUnsent(subject: string | null, workId?: string): Promise<void> {
  if (!subject) return;
  await soon(
    shelves().then(async (all) => {
      const own = (key: string) =>
        workId === undefined ? key.startsWith(keyOf(subject)) : key === keyOf(subject, workId);
      for (const { fingerprint } of await all.list())
        if (own(fingerprint)) await all.delete(fingerprint);
    })
  );
}

/** Takes away what nobody came back for. */
export async function dropOldUnsent(): Promise<void> {
  const before = new Date(Date.now() - MAX_AGE).toISOString();
  await soon(
    shelves().then(async (all) => {
      for (const { fingerprint, savedAt } of await all.list())
        if (savedAt < before) await all.delete(fingerprint);
    })
  );
}
