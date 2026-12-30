import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { sha256 } from '@/shared/utils/sha256';

export type AssetKind = 'image' | 'audio' | 'graphics' | 'sound';
export interface Asset {
  id: string;
  assetId: string;
  version: number;
  name: string;
  rights: string;
  tags: string[];
  kind: AssetKind;
  contentType: string;
  bytes: number;
  sha256: string;
  createdAt: string;
  dependencies: string[];
  usedBy: string[];
  titleUses?: {
    gameId: string;
    title: string;
    mediaId: string;
    draft: boolean;
    releaseIds: string[];
    live: boolean;
  }[];
}
export interface SelectedAsset {
  asset: Asset;
  file: File;
}
export interface NewAsset {
  kind: AssetKind;
  file: File;
  name: string;
  rights: string;
  tags: string[];
  dependencies?: string[];
  previousId?: string;
}
export const contentTypes = {
  'audio/mpeg': 'mp3',
  'audio/wav': 'wav',
  'image/png': 'png',
  'image/jpeg': 'jpg',
  'image/webp': 'webp',
  'image/svg+xml': 'svg',
  'application/json': 'json',
};

export function assetsPath(base: string) {
  const match = /^(\/api\/workspaces\/[^/]+)\/games\/[^/]+$/.exec(base);
  if (!match) throw new Error('Open the title in its workspace first.');
  return match[1] + '/assets';
}

// Each open tool has an independent library. Never carry titles or files across workspaces.
@Injectable()
export class Library {
  private readonly http = inject(HttpClient);
  private readonly versions = signal<Asset[]>([]);
  readonly all = this.versions.asReadonly();
  readonly latest = computed(() => {
    const items = new Map<string, Asset>();
    for (const item of this.all())
      if (item.version > (items.get(item.assetId)?.version ?? 0)) items.set(item.assetId, item);
    return [...items.values()];
  });

  async list(base: string) {
    this.versions.set(
      await firstValueFrom(this.http.get<Asset[]>(assetsPath(base), inlineErrors()))
    );
  }

  async read(base: string, asset: Asset): Promise<SelectedAsset> {
    const blob = await firstValueFrom(
      this.http.get(assetsPath(base) + '/' + asset.id, { ...inlineErrors(), responseType: 'blob' })
    );
    const ext = contentTypes[asset.contentType as keyof typeof contentTypes];
    if (
      !ext ||
      blob.size !== asset.bytes ||
      blob.size > 32 * 1024 ** 2 ||
      (await sha256(blob)) !== asset.sha256
    )
      throw new Error('The saved file could not be verified. Reopen the library.');
    const safe = asset.name.replace(/[^a-z0-9 _.-]/gi, '_').replace(/^\.+/, '') || 'studio';
    return { asset, file: new File([blob], safe + '.' + ext, { type: asset.contentType }) };
  }

  async save(base: string, item: NewAsset) {
    const { file, ...details } = item;
    if (!file.size || file.size > 32 * 1024 ** 2)
      throw new Error('Use a nonempty file up to 32 MiB.');
    if (!item.rights.trim() || !item.name.trim())
      throw new Error('Name the file and record your permission to use it.');
    const path = assetsPath(base);
    const { id } = await firstValueFrom(
      this.http.post<{ id: string }>(
        path,
        {
          dependencies: [],
          ...details,
          contentType: file.type,
          bytes: file.size,
          sha256: await sha256(file),
        },
        inlineErrors()
      )
    );
    const saved = await firstValueFrom(this.http.put<Asset>(path + '/' + id, file, inlineErrors()));
    await this.list(base);
    return saved;
  }

  async remove(base: string, latest: Asset) {
    await firstValueFrom(
      this.http.delete(assetsPath(base) + '/' + latest.assetId, {
        ...inlineErrors(),
        params: { revision: latest.id },
      })
    );
    await this.list(base);
  }
}
