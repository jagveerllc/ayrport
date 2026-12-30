import type { ImageSources } from '../art-editor/art-files';
import type { LoadSource } from '../sound-editor/sound-files';
import type { Asset, Library } from './library';

/** Resolve one private project against its declared workspace dependencies.
 * Publish the resulting links to the editor only after the entire import succeeds. */
export class ProjectSources implements ImageSources {
  readonly origins = new Map<string, Asset>();
  legacy?: { images: Set<string>; assets: Asset[] };
  private readonly versions = new Map<string, Asset>();

  constructor(
    private readonly library: Library,
    private readonly base: string,
    project: Asset
  ) {
    const kind = project.kind === 'sound' ? 'audio' : 'image';
    for (const entry of library.all())
      if (entry.kind === kind && project.dependencies.includes(entry.id))
        this.versions.set(entry.id, entry);
  }

  private version(id: string) {
    const pinned = this.versions.get(id);
    if (!pinned) throw new Error('A saved source is missing from this project.');
    return pinned;
  }

  readonly audio: LoadSource = async (versionId, sourceId) => {
    const asset = this.version(versionId);
    const { file } = await this.library.read(this.base, asset);
    this.origins.set(sourceId, asset);
    return file;
  };

  image(versionId: string, sourceId: string, digest: string) {
    const asset = this.version(versionId);
    if (asset.sha256 !== digest) throw new Error('The saved picture could not be verified.');
    this.origins.set(sourceId, asset);
  }

  // Older artwork files recorded permissions without identifying individual images.
  // Keep the original set even when a newly linked picture uses the same version.
  retain(images: string[], versions?: string[]) {
    const assets = versions ? versions.map((id) => this.version(id)) : [...this.versions.values()];
    if (images.length && assets.length) this.legacy = { images: new Set(images), assets };
  }
}
