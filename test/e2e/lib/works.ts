// Works for the specs: .ayr files packed from the sample game (examples/rocket-run) or from a few lines of HTML, and the
// publishing steps the studio takes, through the API. Every file has an `id` of its own, so it is a title of its own.
import { readdirSync, readFileSync } from 'node:fs';
import { pack } from '../../../spa/ayrport/node_modules/@jagveerllc/ayrport-file/dist/index.js';
import { emailOf, personalWorkspace } from './accounts.ts';
import { ApiError, type Api, type Audience, type StudioWork } from './api.ts';
import { ROOT, RUN } from './env.ts';

const SAMPLE = `${ROOT}examples/rocket-run/`;

export type Files = Record<string, string | Buffer>;
export type Contents = Record<string, unknown>;

export const sampleContents = JSON.parse(readFileSync(`${SAMPLE}ayr.json`, 'utf8')) as Contents;

const sampleFiles: Files = Object.fromEntries(readdirSync(SAMPLE)
  .filter((name) => name !== 'ayr.json').map((name) => [name, readFileSync(SAMPLE + name)]));

/** What every work has to say about itself, for those that say nothing else. Its cover is the sample's. */
const LEAST: Contents = {
  format: '0.9', version: '1.0.0', description: 'An end-to-end test.', language: 'en', creators: [{ name: 'Ada Example' }],
  cover: { file: 'cover.webp', alt: 'A rocket' }, entry: 'index.html', content: { audience: 'everyone', notes: [] },
  accessibility: { features: ['none'], hazards: ['none'], controls: ['fullKeyboardControl', 'fullMouseControl', 'fullTouchControl'] },
};

const packed = async (contents: Contents, files: Files): Promise<Buffer> => {
  const all = { 'ayr.json': JSON.stringify(contents), ...files };
  const { parts, problems } = await pack(Object.entries(all).map(([name, data]) => ({ name, read: () => Buffer.from(data) })));
  if (!parts) throw new Error(problems.map((p) => `${p.rule} ${p.entry ?? ''} ${p.message}`).join('\n'));
  return Buffer.concat(parts);
};

/** A small work of its own, with `files` beside the cover. */
export const ayrFile = (contents: Contents, files: Files) =>
  packed({ ...LEAST, id: crypto.randomUUID(), ...contents }, { 'cover.webp': sampleFiles['cover.webp']!, ...files });

/** A small work as a draft keeps it: an .ayr file, unpacked. It has no cover, because that isn't text. */
export function textProject(title: string, files: Record<string, string>, given: Contents = {}) {
  const { cover: _, ...least } = LEAST;
  const contents = { ...least, id: crypto.randomUUID(), title, ...given };
  return { files: Object.entries({ 'ayr.json': JSON.stringify(contents), ...files }).map(([path, text]) => ({ path, text })) };
}

/** The file of such a draft, with the sample's cover. */
export function packProject({ files }: ReturnType<typeof textProject>): Promise<Buffer> {
  const { 'ayr.json': list, ...rest } = Object.fromEntries(files.map(({ path, text }) => [path, text]));
  return ayrFile(JSON.parse(list!) as Contents, rest);
}

/** The sample with another id, and `data-build="<marker>"` on its <main>, so a player can tell which version it runs. */
export function sampleFile(contents: Contents = {}, marker?: string): Promise<Buffer> {
  const index = sampleFiles['index.html']!.toString('utf8').replace('<main>', marker ? `<main data-build="${marker}">` : '<main>');
  if (marker && !index.includes(marker)) throw new Error('examples/rocket-run/index.html has no <main> to mark');
  return packed({ ...sampleContents, id: crypto.randomUUID(), ...contents }, { ...sampleFiles, 'index.html': index });
}

/** The next version of a title that was made from the sample. */
export const nextVersion = (work: Pick<StudioWork, 'fileId' | 'title'>, marker: string, contents: Contents = {}) =>
  sampleFile({ id: work.fileId, title: work.title, version: '1.1.0', ...contents }, marker);

/** A name unique to this run. */
export const unique = (base: string) => `${base}-${RUN}`;

export const titleOf = (base: string) => `${base.replace(/-/g, ' ')} ${RUN}`;

/** The publisher's Personal workspace, which may publish. */
export const publishingWorkspace = async (publisher: Api) => (await personalWorkspace(publisher)).id;

/** A new private work from a file (the sample by default), checked and active. The sample's title is made from `base`. */
export async function readyWork(publisher: Api, workspaceId: string, base: string, file?: Buffer | Contents): Promise<StudioWork> {
  const bytes = file instanceof Buffer ? file : await sampleFile({ title: titleOf(base), ...file });
  const { workId, releaseId } = await publisher.ready(workspaceId, bytes);
  await publisher.activate(workspaceId, workId, releaseId);
  return publisher.work(workspaceId, workId);
}

export async function publishPublic(publisher: Api, work: StudioWork): Promise<StudioWork> {
  return publishTo(publisher, work, 'Public');
}

/** An audience change is separate from explicitly publishing the active release. */
export async function publishTo(publisher: Api, work: StudioWork, audience: Exclude<Audience, 'Private'>): Promise<StudioWork> {
  await publisher.updateWork(work.workspaceId, work.id, { audience });
  return publisher.setPublished(work.workspaceId, work.id, true);
}

/** Shares the work with a person through an invitation link they accept; returns the share's id. */
export async function shareWith(editor: Api, work: StudioWork, person: Api): Promise<string> {
  const email = emailOf(person);
  const invitation = await editor.inviteToPlay(work.workspaceId, work.id, email);
  if (invitation.status !== 201) throw new ApiError(`invite ${email}: ${invitation.status} ${invitation.text}`, invitation.status);
  const accepted = await person.acceptShare(invitation.json.id, invitation.json.token);
  if (accepted.status !== 200) throw new ApiError(`accept for ${email}: ${accepted.status} ${accepted.text}`, accepted.status);
  return (await editor.people(work.workspaceId, work.id)).find((share) => share.email === email)!.id;
}
