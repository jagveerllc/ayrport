// Games for the specs: the sample package (examples/web-game, built by its package.py), a marked copy with different
// bytes, and the publishing steps the studio takes, through the API.
import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import { emailOf, personalWorkspace } from './accounts.ts';
import { ApiError, type Api, type Audience, type StudioGame } from './api.ts';
import { ROOT, RUN } from './env.ts';
import { zip } from './zip.ts';

const SAMPLE = `${ROOT}examples/web-game/`;

/** examples/web-game/dist/rocket-run.zip, built by its package.py when missing. */
export function sampleZipPath(): string {
  const path = `${SAMPLE}dist/rocket-run.zip`;
  if (!existsSync(path)) execFileSync('python3', [`${SAMPLE}package.py`], { stdio: 'ignore' });
  return path;
}

export const sampleZip = () => readFileSync(sampleZipPath());

/**
 * The sample with `data-build="<marker>"` on its <main>, so its bytes (and digest) differ from the sample's and a
 * player can tell which release it runs. The same five files as package.py packs.
 */
export function markedZip(marker: string): Buffer {
  const index = readFileSync(`${SAMPLE}index.html`, 'utf8').replace('<main>', `<main data-build="${marker}">`);
  if (!index.includes(marker)) throw new Error('examples/web-game/index.html has no <main> to mark');
  return pack(readFileSync(`${SAMPLE}ayrport-game.json`), index);
}

/** The sample with its challenge, as `package.py --gamelets` packs it: `quick-catch`, called Quick Catch. */
export function challengeZip(): Buffer {
  const manifest = JSON.parse(readFileSync(`${SAMPLE}ayrport-game.json`, 'utf8')) as object;
  const gamelets = [{ slug: 'quick-catch', title: 'Quick Catch', objective: 'Catch three rockets in 20 seconds.', durationSeconds: 20 }];
  return pack(JSON.stringify({ ...manifest, gamelets }), readFileSync(`${SAMPLE}index.html`),
    [{ name: 'gamelet.mjs', data: readFileSync(`${SAMPLE}gamelet.mjs`) }]);
}

const pack = (manifest: string | Buffer, index: string | Buffer, more: Parameters<typeof zip>[0] = []) => zip([
  { name: 'ayrport-game.json', data: manifest },
  { name: 'index.html', data: index },
  { name: 'game.mjs', data: readFileSync(`${SAMPLE}game.mjs`) },
  { name: 'style.css', data: readFileSync(`${SAMPLE}style.css`) },
  { name: 'ayrport.v2.js', data: readFileSync(`${ROOT}sdk/javascript/ayrport.v2.js`) },
  ...more,
]);

/** A name unique to this run. */
export const unique = (base: string) => `${base}-${RUN}`;

/** The publisher's Personal workspace, which may publish. */
export const publishingWorkspace = async (publisher: Api) => (await personalWorkspace(publisher)).id;

/** A new private game with `zipBytes` (the sample by default) uploaded, validated and active. */
export async function readyGame(publisher: Api, workspaceId: string, base: string, zipBytes: Buffer = sampleZip()): Promise<StudioGame> {
  const game = await publisher.createGame(workspaceId, unique(base), `${base.replace(/-/g, ' ')} ${RUN}`);
  const upload = await publisher.upload(workspaceId, game.id, zipBytes);
  if (upload.status !== 'Ready') throw new Error(`upload for ${game.slug} ended ${upload.status}: ${upload.errorCode}`);
  const ready = await publisher.game(workspaceId, game.id);
  if (ready.activeReleaseId !== upload.releaseId) throw new Error(`${game.slug}: the upload's release is not active`);
  return ready;
}

export async function publishPublic(publisher: Api, game: StudioGame): Promise<StudioGame> {
  return publishTo(publisher, game, 'Public');
}

/** An audience change is separate from explicitly publishing the active release. */
export async function publishTo(publisher: Api, game: StudioGame, audience: Exclude<Audience, 'Private'>): Promise<StudioGame> {
  await publisher.updateGame(game.workspaceId, game.id, { audience });
  return publisher.setPublished(game.workspaceId, game.id, true);
}

/** Shares the game with a person through an invitation link they accept; returns the share's id. */
export async function shareWith(editor: Api, game: StudioGame, person: Api): Promise<string> {
  const email = emailOf(person);
  const invitation = await editor.inviteToPlay(game.workspaceId, game.id, email);
  if (invitation.status !== 201) throw new ApiError(`invite ${email}: ${invitation.status} ${invitation.text}`, invitation.status);
  const accepted = await person.acceptShare(invitation.json.id, invitation.json.token);
  if (accepted.status !== 200) throw new ApiError(`accept for ${email}: ${accepted.status} ${accepted.text}`, accepted.status);
  return (await editor.people(game.workspaceId, game.id)).find((share) => share.email === email)!.id;
}
