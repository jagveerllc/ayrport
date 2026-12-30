import { HttpClient } from '@angular/common/http';
import { Component, inject, output, signal, viewChild, type OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom } from 'rxjs';
import { SoundEditor } from '../sound-editor/sound-editor';
import { Recorder } from '../recording/recorder';
import { AssetPicker } from './asset-picker';
import { GeneratedSound, type GeneratedTake } from './generated-sound';
import { NoteSuggestions } from './note-suggestions';
import { Library, assetsPath, type Asset } from './library';
import { ProjectSession } from './project-session';

interface Mix {
  file: File;
  credit: string;
}
export interface SoundPlacement extends Mix {
  sources: string[];
}

@Component({
  selector: 'app-sound-studio',
  imports: [FormsModule, SoundEditor, Recorder, AssetPicker, NoteSuggestions, GeneratedSound],
  providers: [Library],
  templateUrl: './sound-studio.html',
})
export class SoundStudio extends ProjectSession implements OnInit {
  readonly placed = output<SoundPlacement>();
  protected readonly projectKind = 'sound';
  protected readonly editor = viewChild.required(SoundEditor);
  protected readonly tabs = ['Library', 'Record', 'Suggest notes', 'Generate sound'] as const;
  protected readonly panel = signal<(typeof this.tabs)[number] | null>(null);
  protected readonly limit = signal(96);
  protected rights = false;
  protected credit = '';
  protected mix?: File;
  private readonly http = inject(HttpClient);

  async ngOnInit() {
    try {
      const url = assetsPath(this.base()).replace(/assets$/, 'usage');
      const usage = await firstValueFrom(
        this.http.get<{ limits: Record<string, number> }>(url, inlineErrors())
      );
      this.limit.set(Math.min(96, usage.limits?.['upload_bytes_mb'] ?? 96));
    } catch {
      /* Upload also verifies the current workspace limit. */
    }
  }

  protected hidePanel() {
    // Import can finish before the panel refreshes its list and releases the busy state.
    this.panelBusy.set(false);
    this.panel.set(null);
  }
  protected sourceIds() {
    return this.editor().clipIds();
  }
  protected async add(asset: Asset, file: File) {
    this.remember(await this.editor().addClip(file), asset);
  }
  protected take(file: File, take?: GeneratedTake) {
    void this.attempt(async () => {
      await this.editor().addClip(file, take?.credit, take ? JSON.stringify(take.evidence) : '');
      this.hidePanel();
    });
  }
  protected clearPreview() {
    if (this.preview()) URL.revokeObjectURL(this.preview());
    this.preview.set('');
    this.mix = undefined;
    this.rights = false;
  }
  protected review({ file, credit }: Mix) {
    this.clearPreview();
    this.editor().stop();
    this.error.set('');
    this.mix = file;
    this.credit = credit;
    this.hidePanel();
    this.preview.set(URL.createObjectURL(file));
    this.modal().nativeElement.scrollTop = 0;
  }
  protected place() {
    if (
      !this.mix ||
      !this.rights ||
      this.mix.size > this.limit() * 1048576 ||
      this.disabled() ||
      this.busy()
    )
      return;
    const sources = [
      ...new Set([this.parent(), ...this.dependencies()].flatMap((a) => (a ? [a.id] : []))),
    ];
    const placement = { file: this.mix, credit: this.credit.trim(), sources };
    this.clearPreview();
    this.placed.emit(placement);
  }
}
