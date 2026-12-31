// The Ayrport API (docs/contracts.md, docs/workspaces.md) as one person, for setting up and checking what the browser
// does. `new Api('publisher')` signs requests with that person's token; `new Api()` sends none, as an anonymous
// visitor's browser does.
import { userToken } from './accounts.ts';
import { APP } from './env.ts';
import { spend } from './pace.ts';

export type Result<T = unknown> = { status: number; json: T; text: string; headers: Headers };
export type Problem = { code?: string; detail?: string };

export type Role = 'Owner' | 'Admin' | 'Member' | 'Viewer';
export type Audience = 'Private' | 'People' | 'Team' | 'Unlisted' | 'Public';
export type Workspace = {
  id: string;
  slug: string;
  name: string;
  kind: 'Personal' | 'Team';
  role: Role;
  canPublish: boolean;
  paidThrough: string | null;
};
type WorkSummary = {
  id: string;
  workspaceId: string;
  slug: string;
  title: string;
  description: string;
  audience: Audience;
  isPublished: boolean;
  hasValidatedRelease: boolean;
};
export type StudioWork = WorkSummary & {
  stateToken: string;
  isHidden: boolean;
  metadataRevision: number;
  liveMetadataRevision: number;
  activeReleaseId: string | null;
  labels: Record<string, string | boolean>;
  suitability: 'general' | 'mature';
  contentNotes: string;
};
export type WorkView = { id: string; slug: string; title: string; description: string };
export type Upload = { id: string; workId: string; status: 'Pending' | 'Processing' | 'Ready' | 'Failed'; releaseId: string | null; errorCode: string | null };
export type Release = {
  id: string;
  sha256: string;
  version: string | null;
  notes: string | null;
};
export type Launch = { embedUrl: string; contentOrigin: string; bridgeNonce: string; expiresAt: string; canSave: boolean };
export type MediaKind = 'logo' | 'illustration' | 'screenshot';
export type Rendition = { url: string; width: number; height: number };
export type MediaImage = { id: string; kind: MediaKind; altText: string; caption: string | null; public: boolean; renditions: Record<string, Rendition> };
export type StudioMedia = {
  id: string;
  kind: MediaKind;
  position: number;
  altText: string;
  caption: string | null;
  status: 'Pending' | 'Processing' | 'Ready' | 'Failed';
  errorCode: string | null;
  image: MediaImage | null;
};
export type PlayerWork = WorkView & { media: { logo: MediaImage | null; gallery: MediaImage[] } };
/** The studio's retention notice (docs/configuration.md, "Retention"). */
export type Retention = {
  builds: { reason: 'publishing-ended' | 'hidden'; since: string; removeAt: string } | null;
  releases: { releaseId: string; inactiveSince: string; removeAt: string }[];
};
export type PersonShare = { id: string; email: string; expiresAt: string | null };
export type CreatedShareInvitation = {
  id: string;
  email: string;
  status: 'Pending' | 'Accepted' | 'Declined' | 'Revoked' | 'Expired';
  invitedBy: string | null;
  createdAt: string;
  expiresAt: string;
  accessExpiresAt: string | null;
  token: string;
  link: string;
};
export type DeletedData = { deleted: Record<string, number> };

/** A request that must succeed failed. */
export class ApiError extends Error {
  readonly status: number;

  constructor(message: string, status: number) {
    super(message);
    this.status = status;
  }
}

/** Calls whose route the backend rate-limits per subject or client address (lib/pace.ts). */
function policyOf(method: string, path: string): 'launch' | 'upload' | 'media' | null {
  if (method !== 'POST') return null;
  const route = path.split('?')[0]!;
  if (/\/works\/[^/]+\/media$/.test(route)) return 'media';
  if (/^\/works\/[^/]+\/launch$/.test(route)) return 'launch';
  if (/\/uploads$/.test(route)) return 'upload';
  return null;
}

export class Api {
  private token = '';
  private fetchedAt = 0;

  /** The person, or null for no token. */
  readonly username: string | null;

  constructor(username: string | null = null) {
    this.username = username;
  }

  get name(): string {
    return this.username ?? 'anonymous';
  }

  private async auth(): Promise<Record<string, string>> {
    if (!this.username) return {};
    // Access tokens last a few minutes. Take a new one every minute.
    if (Date.now() - this.fetchedAt > 60_000) {
      this.token = await userToken(this.username);
      this.fetchedAt = Date.now();
    }
    return { Authorization: `Bearer ${this.token}` };
  }

  /** Any request under /api; never throws on an HTTP status. A Buffer body is sent as a ZIP upload. */
  async call<T = unknown>(method: string, path: string, body?: unknown, headers: Record<string, string> = {}): Promise<Result<T>> {
    const all: Record<string, string> = { ...(await this.auth()), ...headers };
    let payload: string | Blob | FormData | undefined;
    if (body instanceof FormData) payload = body;
    else if (body instanceof Buffer) {
      all['Content-Type'] ??= 'application/zip';
      payload = new Blob([new Uint8Array(body)]);
    } else if (body !== undefined) {
      all['Content-Type'] = 'application/json';
      payload = JSON.stringify(body);
    }
    const policy = policyOf(method, path);
    if (policy) await spend(policy);
    const res = await fetch(`${APP}/api${path}`, { method, headers: all, body: payload, redirect: 'manual' });
    const text = await res.text();
    let json: unknown = null;
    try {
      json = JSON.parse(text);
    } catch {
      /* not JSON */
    }
    return { status: res.status, json: json as T, text, headers: res.headers };
  }

  /** A GET under /api read as bytes (a download); never throws on an HTTP status. */
  async download(path: string): Promise<{ status: number; body: Buffer; headers: Headers }> {
    const res = await fetch(`${APP}/api${path}`, { headers: await this.auth(), redirect: 'manual' });
    return { status: res.status, body: Buffer.from(await res.arrayBuffer()), headers: res.headers };
  }

  /** A request that must succeed (2xx); returns the JSON body. */
  async ok<T = unknown>(method: string, path: string, body?: unknown, headers?: Record<string, string>): Promise<T> {
    const r = await this.call<T>(method, path, body, headers);
    if (r.status < 200 || r.status >= 300) throw new ApiError(`${this.name}: ${method} ${path} → ${r.status} ${r.text.slice(0, 500)}`, r.status);
    return r.json;
  }

  get = <T = unknown>(path: string) => this.ok<T>('GET', path);
  post = <T = unknown>(path: string, body?: unknown) => this.ok<T>('POST', path, body);
  put = <T = unknown>(path: string, body?: unknown) => this.ok<T>('PUT', path, body);

  workspaces = () => this.get<Workspace[]>('/workspaces');

  async personal(): Promise<Workspace> {
    const personal = (await this.workspaces()).find((w) => w.kind === 'Personal');
    if (!personal) throw new Error(`${this.name} has no Personal workspace`);
    return personal;
  }

  work = (workspaceId: string, workId: string) => this.get<StudioWork>(`/workspaces/${workspaceId}/works/${workId}`);

  createWork = (workspaceId: string, slug: string, title: string, description = 'An end-to-end test game.') =>
    this.post<WorkSummary>(`/workspaces/${workspaceId}/works`, { slug, title, description });

  /** Changes the work's details or audience; returns the studio work. */
  async updateWork(workspaceId: string, workId: string, change: Partial<Pick<StudioWork, 'title' | 'description' | 'audience' | 'suitability' | 'contentNotes'>>): Promise<StudioWork> {
    const work = await this.work(workspaceId, workId);
    return this.put<StudioWork>(`/workspaces/${workspaceId}/works/${workId}`, {
      stateToken: work.stateToken,
      title: change.title ?? work.title,
      description: change.description ?? work.description,
      audience: change.audience ?? work.audience,
      suitability: change.suitability,
      contentNotes: change.contentNotes,
    });
  }

  async setPublished(workspaceId: string, workId: string, published: boolean): Promise<StudioWork> {
    const path = `/workspaces/${workspaceId}/works/${workId}/publication`;
    if (!published) return this.put<StudioWork>(path, { published });
    const work = await this.work(workspaceId, workId);
    return this.put<StudioWork>(path, {
      published,
      expected: { revision: work.metadataRevision, liveRevision: work.liveMetadataRevision, audience: work.audience, activeReleaseId: work.activeReleaseId },
    });
  }

  releases = (workspaceId: string, workId: string) => this.get<Release[]>(`/workspaces/${workspaceId}/works/${workId}/releases`);

  activate = (workspaceId: string, workId: string, releaseId: string) =>
    this.call<Problem>('PUT', `/workspaces/${workspaceId}/works/${workId}/active-release`, { releaseId });

  /** Uploads a ZIP and waits for the processor to finish with it; returns the upload as it ended. */
  async upload(workspaceId: string, workId: string, zip: Buffer, headers?: Record<string, string>): Promise<Upload> {
    headers = { 'Ayrport-Release-Schema': '3', ...headers };
    let upload = await this.ok<Upload>('POST', `/workspaces/${workspaceId}/works/${workId}/uploads`, zip, headers);
    const until = Date.now() + 120_000;
    while (upload.status === 'Pending' || upload.status === 'Processing') {
      if (Date.now() > until) throw new Error(`upload ${upload.id} is still ${upload.status}`);
      await new Promise((resolve) => setTimeout(resolve, 1000));
      upload = await this.get<Upload>(`/workspaces/${workspaceId}/works/${workId}/uploads/${upload.id}`);
    }
    return upload;
  }

  // People shares (docs/contracts.md): an invitation link for an email address.

  unshare = (workspaceId: string, workId: string, shareId: string) =>
    this.ok('DELETE', `/workspaces/${workspaceId}/works/${workId}/people/${encodeURIComponent(shareId)}`);

  people = (workspaceId: string, workId: string) => this.get<PersonShare[]>(`/workspaces/${workspaceId}/works/${workId}/people`);

  /** An invitation link to play, for an email address; 201 whether or not the address has an account. */
  inviteToPlay = (workspaceId: string, workId: string, email: string, expiresAt?: string) =>
    this.call<CreatedShareInvitation & Problem>('POST', `/workspaces/${workspaceId}/works/${workId}/people/invitations`, { email, expiresAt });

  shareInvitations = () => this.get<{ id: string; workId: string; workTitle: string }[]>('/share-invitations');

  acceptShare = (invitationId: string, token: string | null) =>
    this.call<{ workId: string; expiresAt: string | null } & Problem>('POST', `/share-invitations/${invitationId}/accept`, { token });

  // The player's own data.

  mySaves = () => this.get<{ workId: string; workTitle: string; slot: string; revision: string }[]>('/me/saves');

  deleteMyData = (confirm: string) => this.call<DeletedData & Problem>('POST', '/me/data/delete', { confirm });

  /** The player's view of a work: 200 with its card and media, or the status that refused it. */
  details = (workId: string, preview = false) => this.call<PlayerWork & Problem>('GET', `/works/${workId}${preview ? '?preview=true' : ''}`);

  // Work media (docs/media.md).

  /** POST .../media as a multipart form; 202 with the Pending image, or the problem. */
  addMedia(workspaceId: string, workId: string, image: { file: Buffer; name?: string; type?: string; kind: MediaKind; altText?: string; caption?: string }, headers: Record<string, string> = {}) {
    const form = new FormData();
    form.append('file', new Blob([new Uint8Array(image.file)], { type: image.type ?? 'image/png' }), image.name ?? 'image.png');
    form.append('kind', image.kind);
    if (image.altText !== undefined) form.append('altText', image.altText);
    if (image.caption !== undefined) form.append('caption', image.caption);
    return this.call<StudioMedia & Problem>('POST', `/workspaces/${workspaceId}/works/${workId}/media`, form, headers);
  }

  /** Uploads an image and waits until the processor has finished with it; returns it as it ended. */
  async media(workspaceId: string, workId: string, image: Parameters<Api['addMedia']>[2]): Promise<StudioMedia> {
    const added = await this.addMedia(workspaceId, workId, image);
    if (added.status !== 202) throw new ApiError(`${this.name}: media upload → ${added.status} ${added.text}`, added.status);
    let item = added.json;
    const until = Date.now() + 120_000;
    while (item.status === 'Pending' || item.status === 'Processing') {
      if (Date.now() > until) throw new Error(`media ${item.id} is still ${item.status}`);
      await new Promise((resolve) => setTimeout(resolve, 1000));
      item = await this.get<StudioMedia>(`/workspaces/${workspaceId}/works/${workId}/media/${item.id}`);
    }
    return item;
  }

  studioMedia = (workspaceId: string, workId: string) => this.get<{ items: StudioMedia[] }>(`/workspaces/${workspaceId}/works/${workId}/media`);

  /** The newest titles of the catalog: what this run made is on its first page. */
  catalog = async () => (await this.get<{ items: WorkView[] }>('/works?sort=new')).items;

  launch = (workId: string, preview = false) => this.call<Launch & Problem>('POST', `/works/${workId}/launch${preview ? '?preview=true' : ''}`);
}
