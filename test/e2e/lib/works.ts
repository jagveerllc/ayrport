// Poems, graphics and tracks: written in the Studio as editions, not uploaded as a build (docs/media.md).
import { type Api, type StudioGame } from './api.ts';
import { publishPublic, unique } from './games.ts';
import { RUN } from './env.ts';

type Kind = 'poem' | 'image' | 'track';
type Track = { id: string; status: 'Pending' | 'Processing' | 'Ready' | 'Failed'; errorCode?: string };

/** A quiet tone as a WAV file: 16-bit PCM, mono. */
export function wav(seconds: number, rate = 22_050): Buffer {
  const samples = Buffer.alloc(seconds * rate * 2);
  for (let i = 0; i < seconds * rate; i++) samples.writeInt16LE(Math.round(6000 * Math.sin((i * 2 * Math.PI * 220) / rate)), i * 2);
  const header = Buffer.alloc(44);
  header.write('RIFF', 0, 'latin1');
  header.writeUInt32LE(36 + samples.length, 4);
  header.write('WAVEfmt ', 8, 'latin1');
  header.writeUInt32LE(16, 16);
  header.writeUInt16LE(1, 20);
  header.writeUInt16LE(1, 22);
  header.writeUInt32LE(rate, 24);
  header.writeUInt32LE(rate * 2, 28);
  header.writeUInt16LE(2, 32);
  header.writeUInt16LE(16, 34);
  header.write('data', 36, 'latin1');
  header.writeUInt32LE(samples.length, 40);
  return Buffer.concat([header, samples]);
}

/** Uploads a recording and waits until the processor has finished with it; returns it as it ended. */
export async function uploadTrack(publisher: Api, workspaceId: string, workId: string, recording: Buffer): Promise<Track> {
  const path = `/workspaces/${workspaceId}/games/${workId}/audio`;
  const { id } = await publisher.ok<{ id: string }>('POST', path, recording, { 'Content-Type': 'audio/wav' });
  const until = Date.now() + 120_000;
  for (;;) {
    const track = await publisher.get<Track>(`${path}/${id}`);
    if (track.status === 'Ready' || track.status === 'Failed') return track;
    if (Date.now() > until) throw new Error(`recording ${id} is still ${track.status}`);
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
}

/** A work of its kind with its first edition, which previews show at once. */
export async function draftWork(publisher: Api, workspaceId: string, kind: Kind, content: (workId: string) => Promise<object>): Promise<StudioGame> {
  const { id } = await publisher.post<{ id: string }>(`/workspaces/${workspaceId}/games`, {
    slug: unique(`${publisher.name}-${kind}`), title: `A ${kind} ${RUN}`, description: `Made for the tests.`, kind,
  });
  const edition = await content(id);
  const { stateToken } = await publisher.game(workspaceId, id);
  await publisher.post(`/workspaces/${workspaceId}/games/${id}/editions`, { author: 'A. Maker', language: 'en', stateToken, ...edition });
  return publisher.game(workspaceId, id);
}

export const publishWork = async (publisher: Api, workspaceId: string, kind: Kind, content: (workId: string) => Promise<object>) =>
  publishPublic(publisher, await draftWork(publisher, workspaceId, kind, content));
