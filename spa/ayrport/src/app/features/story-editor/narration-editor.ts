import { Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Recorder } from '../recording/recorder';
import { decodeAudio, wav } from '../sound-editor/sound-files';
import { AssetPicker } from '../studio-media/asset-picker';
import { GeneratedSound } from '../studio-media/generated-sound';
import type { MediaJob } from '../studio-media/job-client';
import { Library, type SelectedAsset } from '../studio-media/library';
import { mp3 } from '../studio-media/mp3';
import { mixScene, replaceTake, type Take } from './narration';
import { editTakes, transcript, type EditedScene } from './story';
import { assetPath, sha256 } from './story-files';

export interface NarrationFile {
  source: EditedScene;
  path: string;
  file: File;
  hash: string;
  change: Partial<EditedScene>;
}

interface Candidate {
  file: File;
  credit: string;
  evidence?: MediaJob;
  versionId?: string;
}

@Component({
  selector: 'app-narration-editor',
  imports: [FormsModule, Recorder, AssetPicker, GeneratedSound],
  providers: [Library],
  templateUrl: './narration-editor.html',
})
export class NarrationEditor {
  readonly scene = input.required<EditedScene>();
  readonly files = input.required<ReadonlyMap<string, Blob>>();
  readonly base = input.required<string>();
  readonly attached = output<NarrationFile>();
  readonly changed = output<Partial<EditedScene>>();
  private readonly destroy = inject(DestroyRef);
  protected readonly lines = computed(() => transcript(this.scene()));
  protected readonly takes = computed(() => this.scene().narration?.takes ?? []);
  protected readonly target = signal('scene');
  protected readonly voiceJobs = signal(false);
  protected readonly line = computed(() =>
    this.lines().find((line) => 'line-' + line.id === this.target())
  );
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly library = signal(false);
  protected readonly candidate = signal<Candidate | null>(null);
  protected readonly mix = signal<NarrationFile | null>(null);
  protected readonly preview = signal('');
  private sourceText = '';
  protected credit = '';
  protected consent = false;
  protected caption = '';

  constructor() {
    this.destroy.onDestroy(() => this.clear());
  }

  protected clear() {
    if (this.preview()) URL.revokeObjectURL(this.preview());
    this.preview.set('');
    this.mix.set(null);
    this.candidate.set(null);
    this.error.set('');
    this.consent = false;
    this.credit = '';
    this.caption = '';
  }

  protected choose(asset: SelectedAsset) {
    if (asset.asset.kind !== 'audio') {
      this.error.set('Choose a WAV or MP3 from the library.');
      return;
    }
    this.library.set(false);
    this.stage({ file: asset.file, credit: asset.asset.rights, versionId: asset.asset.id });
  }

  protected stage(candidate: Candidate) {
    if (this.busy() || this.destroy.destroyed) return;
    this.clear();
    this.sourceText = this.scene().text;
    this.credit = candidate.credit;
    this.candidate.set(candidate);
    this.preview.set(URL.createObjectURL(candidate.file));
  }

  protected async saveTake({ file, evidence, versionId }: Candidate) {
    const source = this.scene();
    const line = this.line();
    const effect = this.target() === 'effect';
    const credit = this.credit.trim();
    const caption = this.caption.trim();
    if (!this.consent || !credit || (effect && !caption)) return;
    await this.run(async () => {
      if (!effect && this.sourceText !== source.text)
        throw new Error('The transcript changed. Choose the recording again.');
      if (this.target() !== 'scene' && !effect && !line)
        throw new Error('Select the paragraph again.');
      if (
        evidence?.operation === 'voice' &&
        (!line || evidence.transcriptSha256 !== (await sha256(new Blob([line.text]))))
      )
        throw new Error('This take belongs to different text. Review this paragraph again.');
      // Browser captures may be WebM or MP4. Keep them playable in other
      // browsers and within the existing 32 MiB private draft-file limit.
      const audio = await decodeAudio(file);
      if (audio.duration < 0.1) throw new Error('Record at least 0.1 seconds.');
      if (!/^audio\/(mpeg|wav)$/.test(file.type) || file.size > 32 * 1024 ** 2) {
        file = wav(audio, 'take.wav');
        if (file.size > 32 * 1024 ** 2) file = await mp3(file);
      }
      const take: Take = {
        path: 'takes/' + crypto.randomUUID() + '.bin',
        name: file.name.slice(0, 120),
        credit,
        consentAt: new Date().toISOString(),
        evidence,
        versionId,
        transcript: effect ? '' : (line?.text ?? source.text),
        paragraph: line?.id,
        ...(effect ? { effect: { caption, start: 0, level: 0.4 } } : {}),
      };
      const takes = replaceTake(source.narration?.takes ?? [], take);
      if (takes.length > 100) throw new Error('Keep up to 100 takes per scene.');
      const hash = await sha256(file);
      this.check(source);
      this.attached.emit({ source, path: take.path, file, hash, change: editTakes(source, takes) });
      this.clear();
    });
  }

  protected remove(take: Take) {
    this.update(this.takes().filter((t) => t !== take));
  }

  protected changeEffect(take: Take, change: Partial<NonNullable<Take['effect']>>) {
    this.update(
      this.takes().map((t) => (t !== take ? t : { ...t, effect: { ...t.effect!, ...change } }))
    );
  }

  private update(takes: Take[]) {
    this.clear();
    this.changed.emit(editTakes(this.scene(), takes));
  }

  protected async render() {
    this.clear();
    const source = this.scene();
    await this.run(async () => {
      const { file, measured, cues, captions } = await mixScene(source, this.files());
      const path = assetPath(file.name, file.type, new Set(this.files().keys()));
      const hash = await sha256(file);
      this.check(source);
      this.mix.set({
        source,
        path,
        file,
        hash,
        change: {
          audio: path,
          durationSeconds: Math.ceil(measured),
          paragraphCueSeconds: cues,
          captions,
          reviewParagraphs: true,
          narration: { takes: source.narration!.takes, mixedSeconds: measured },
        },
      });
      this.preview.set(URL.createObjectURL(file));
    });
  }

  protected accept(mix: NarrationFile) {
    if (mix.source !== this.scene()) {
      this.error.set('The scene changed. Mix again before attaching.');
      return;
    }
    this.attached.emit(mix);
    this.clear();
  }

  private check(source: EditedScene) {
    if (this.destroy.destroyed || source !== this.scene())
      throw new Error('The scene changed. Review and try again.');
  }

  private async run(action: () => Promise<void>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await action();
    } catch (error) {
      this.error.set(error instanceof Error ? error.message : 'Could not read this sound.');
    } finally {
      this.busy.set(false);
    }
  }
}
