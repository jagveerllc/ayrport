import { Injectable } from '@angular/core';
import {
  RequestError,
  type Save,
  type Services,
  type Settings,
  type Shelves,
  deviceServices,
  openShelves,
} from '@jagveerllc/ayrport-player/messages';
import type { LaunchContents } from './launch';

const DATABASE = 'ayrport.progress';

/** What a visitor has of one work in this browser. */
export interface DeviceProgress {
  savedAt: string;
  saves: Save[];
  settings: Settings;
  /** The best score of each board, and the achievements. */
  scores: { board: string; score: number }[];
  achievements: string[];
}

/**
 * A visitor's progress. It stays in this browser, by the same rules as in every player of the format, and belongs to the
 * title: a new version goes on with it.
 */
@Injectable({ providedIn: 'root' })
export class DeviceProgressStore {
  private opened?: Promise<Shelves>;

  private shelves(): Promise<Shelves> {
    this.opened ??= openShelves(DATABASE).catch((error: unknown) => {
      this.opened = undefined;
      throw error;
    });
    return this.opened;
  }

  /** The format's services on this device, or `null` when the browser keeps nothing here. */
  async services(workId: string, contents: LaunchContents): Promise<Services | null> {
    try {
      const { id, version, title, language } = contents;
      const shelf = (await this.shelves()).shelf(workId, {
        id,
        version,
        title,
        language,
        creators: [],
      });
      // Ask the browser to keep it for good. It may ask the person, so nothing waits for that (ID-14).
      void navigator.storage?.persist?.().catch(() => false);
      return deviceServices(shelf, { version });
    } catch {
      return null;
    }
  }

  /** The progress in this browser that this person hasn't decided about since it last changed. */
  async offer(workId: string, subject: string): Promise<DeviceProgress | null> {
    const all = await this.shelves();
    const about = (await all.list()).find((one) => one.fingerprint === workId);
    if (!about) return null;
    const values = await all.values(workId);
    if (values.get(`left/${subject}`) === about.savedAt) return null;
    const named = (start: string) =>
      [...values.keys()]
        .filter((name) => name.startsWith(start))
        .map((name) => name.slice(start.length));
    const progress: DeviceProgress = {
      savedAt: about.savedAt,
      saves: named('save/').map((slot) => ({
        ...(values.get(`save/${slot}`) as Save),
        slot,
        data: values.get(`data/${slot}`),
      })),
      settings: (values.get('settings') as Settings | undefined) ?? {},
      scores: named('score/').map((board) => ({
        board,
        score: values.get(`score/${board}`) as number,
      })),
      achievements: named('achievement/'),
    };
    // A setting alone, such as the volume, is not worth a question.
    const { saves, scores, achievements } = progress;
    return saves.length || scores.length || achievements.length ? progress : null;
  }

  /** Remembers that this person left it here. Somebody who plays on changes it, and then it is offered again. */
  async leave(workId: string, subject: string, { savedAt }: DeviceProgress): Promise<void> {
    await (
      await this.shelves()
    )
      .shelf(workId)
      .use(async (values) => values.set(`left/${subject}`, savedAt));
  }

  async delete(workId: string): Promise<void> {
    await (await this.shelves()).delete(workId);
  }
}

/**
 * Puts a visitor's saves in the place of those in the account, and adds the rest to it. A save that changed since `replaced`
 * was read stops it, and then the device keeps everything.
 */
export async function moveToAccount(
  { saves, settings, scores, achievements }: DeviceProgress,
  account: Required<Pick<Services, 'saves' | 'settings' | 'scores' | 'achievements'>>,
  replaced: readonly { slot: string; revision: number }[]
): Promise<void> {
  const revisionOf = (slot: string) => replaced.find((one) => one.slot === slot)?.revision ?? null;
  for (const { slot, data } of saves) await account.saves.save(slot, data, revisionOf(slot));
  // What the account has beside them belongs to another way through the work.
  if (saves.length)
    for (const { slot, revision } of replaced)
      if (!saves.some((save) => save.slot === slot)) await account.saves.delete(slot, revision);
  if (Object.keys(settings).length) await account.settings.update(settings);
  // A later version of the work may not have this board or achievement any more.
  const known = (error: unknown) => {
    if (!(error instanceof RequestError && error.code === 'not-found')) throw error;
  };
  for (const { board, score } of scores)
    await Promise.resolve(account.scores.submit({ id: board, order: '' }, score)).catch(known);
  for (const id of achievements)
    await Promise.resolve(account.achievements.unlock(id)).catch(known);
}
