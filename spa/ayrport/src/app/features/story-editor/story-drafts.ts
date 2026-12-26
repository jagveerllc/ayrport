import type { EditedStory } from './story';

/** What the editor keeps in this browser between visits: the story as it is being written, and its files. */
export interface StoryDraft {
  story: EditedStory;
  /** The build it was opened from, or that was made of it last. */
  release: string | null;
  /** It has changes that no build has. */
  changed: boolean;
}

const STORE = 'drafts';

/** One person's draft of one story. The files are stored apart from the text, which is saved while they type. */
export class StoryDrafts {
  constructor(
    private readonly factory: IDBFactory,
    private readonly person: string,
    private readonly title: string
  ) {}

  private get key(): string[] {
    return [this.person, this.title];
  }

  /** The draft and all its files: an array sorts after every string. */
  private get everything(): IDBKeyRange {
    return IDBKeyRange.bound(this.key, [...this.key, []]);
  }

  async read(): Promise<{ draft: StoryDraft; files: Map<string, Blob> } | null> {
    const [keys, values] = await this.run('readonly', (store) => [
      store.getAllKeys(this.everything),
      store.getAll(this.everything),
    ]);
    if ((keys as IDBValidKey[]).length === 0) return null;
    const entries = (keys as string[][]).map((key, i): [string, unknown] => [
      key[2] ?? '',
      (values as unknown[])[i],
    ]);
    const draft = entries.find(([path]) => !path)?.[1] as StoryDraft | undefined;
    return draft
      ? { draft, files: new Map(entries.filter(([path]) => path) as [string, Blob][]) }
      : null;
  }

  async write(draft: StoryDraft): Promise<void> {
    await this.run('readwrite', (store) => [store.put(draft, this.key)]);
  }

  async addFile(path: string, file: Blob): Promise<void> {
    await this.run('readwrite', (store) => [store.put(file, [...this.key, path])]);
  }

  /** Starts over with another story. */
  async replace(draft: StoryDraft, files: ReadonlyMap<string, Blob>): Promise<void> {
    await this.run('readwrite', (store) => [
      store.delete(this.everything),
      store.put(draft, this.key),
      ...[...files].map(([path, file]) => store.put(file, [...this.key, path])),
    ]);
  }

  async delete(): Promise<void> {
    await this.run('readwrite', (store) => [store.delete(this.everything)]);
  }

  private async run(
    mode: IDBTransactionMode,
    work: (store: IDBObjectStore) => IDBRequest[]
  ): Promise<unknown[]> {
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const request = this.factory.open('ayrport.stories', 1);
      request.onupgradeneeded = () => request.result.createObjectStore(STORE);
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    });
    try {
      return await new Promise((resolve, reject) => {
        const transaction = db.transaction(STORE, mode);
        const requests = work(transaction.objectStore(STORE));
        transaction.oncomplete = () => resolve(requests.map((request) => request.result));
        transaction.onabort = () => reject(transaction.error);
      });
    } finally {
      db.close();
    }
  }
}
