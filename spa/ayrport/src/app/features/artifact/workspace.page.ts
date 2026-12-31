import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { DomSanitizer } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { errorMessage, problemCode } from '@jagveerllc/platform/http';
import { ConfirmDialogComponent, Dialog, trackUnsavedChanges } from '@jagveerllc/platform/ui';
import { ArtifactMediaJobs } from './media-jobs';
import { ArtifactAssistant } from './artifact-assistant';
import { ArtifactFiles } from './artifact-files';
import { ProjectSession, changedFiles } from './project-session';
import { StudioStart } from '../studio/studio-start';
import type { GameRelease } from '../studio/studio-release-details';

import { Instance } from '@/core/instance';
import { sourceOnly } from './project';
import { examples } from './managed';

type Pane = 'assistant' | 'templates' | 'files' | 'preview' | 'history';

@Component({
  selector: 'app-artifact-workspace',
  imports: [
    ArtifactMediaJobs,
    ArtifactAssistant,
    ArtifactFiles,
    RouterLink,
    DatePipe,
    ConfirmDialogComponent,
    Dialog,
  ],
  templateUrl: './workspace.page.html',
  styleUrl: './workspace.page.css',
})
export class ArtifactWorkspacePage {
  protected readonly canBuild = inject(Instance).managedBuilds;
  protected readonly examples = examples;
  protected compile() {
    return this.run('Building in isolation', async () => {
      await this.session.compile();
      this.notice.set('Build saved. Test the generated files before saving a version.');
    });
  }
  protected readonly session = new ProjectSession();
  protected readonly editableProject = computed(() => {
    const project = this.session.project();
    return project && sourceOnly(project);
  });
  protected readonly draft = this.session.draft;
  protected readonly candidate = this.session.candidate;
  protected readonly pane = signal<Pane>('files');
  private readonly activity = signal('');
  protected readonly applying = signal(false);
  protected readonly importing = signal(false);
  protected readonly action = computed(() =>
    this.applying() ? 'Saving changes' : this.activity()
  );
  protected readonly busy = computed(() => (this.importing() ? 'Importing files' : this.action()));
  protected readonly notice = signal('');
  protected readonly problem = signal('');
  protected readonly brief = signal('');
  protected readonly pending = signal<GameRelease | File | string | null>(null);
  protected readonly replacementName = computed(() => {
    const source = this.pending();
    if (!source) return '';
    if (typeof source === 'string')
      return 'the example “' + (examples.find((item) => item.id === source)?.title ?? source) + '”';
    if (source instanceof File) return 'the archive “' + source.name + '”';
    return (
      'version ' + (source.version || source.createdAt) + ' (' + source.sha256.slice(0, 12) + ')'
    );
  });
  protected readonly checkedPlayback = signal(false);
  protected readonly confirmVersion = signal(false);
  protected readonly conflicts = computed(() => {
    const comparison = this.session.comparison();
    const project = this.session.project();
    return comparison && project ? changedFiles(project, comparison.other.draft?.content) : [];
  });
  private readonly sanitizer = inject(DomSanitizer);
  protected readonly testUrl = computed(() => {
    // ArtifactCandidate validates the origin, run ID, scheme and one-time ticket before exposing a session.
    const session = this.candidate.preview();
    return session ? this.sanitizer.bypassSecurityTrustResourceUrl(session.embedUrl) : null;
  });
  constructor() {
    trackUnsavedChanges(() => this.importing() || this.candidate.saving());
    const info = inject(Router).currentNavigation()?.extras.info;
    if (info instanceof StudioStart)
      this.brief.set(info.takeBrief(this.session.author, this.session.id));
    void this.load();
  }
  protected load() {
    return this.run('Opening project', async () => {
      await this.session.open();
      this.pane.set('files');
    });
  }
  saveDraft() {
    return this.draft.leave();
  }
  protected async run(status: string, action: () => Promise<void>) {
    if (this.busy()) return;
    this.problem.set('');
    this.notice.set('');
    this.activity.set(status);
    try {
      await action();
    } catch (e) {
      if (problemCode(e) === 'test-expired') {
        void this.candidate.cancel();
        this.problem.set(
          'The private preview expired or did not load. Run Test again and check playback before saving.'
        );
      } else this.problem.set(errorMessage(e));
    } finally {
      this.activity.set('');
    }
  }
  protected save() {
    return this.run('Saving', async () => {
      await this.draft.flush();
    });
  }
  protected compare() {
    return this.run('Checking changes', () => this.session.compare());
  }
  protected keep() {
    return this.run('Saving your draft', () => this.session.keepMine());
  }
  protected show(pane: Pane) {
    this.confirmVersion.set(false);
    this.pane.set(pane);
    if (pane === 'history') void this.run('Loading versions', () => this.session.history());
  }
  protected preview() {
    return this.run('Preparing test', async () => {
      await this.candidate.start();
      this.show('preview');
    });
  }
  protected stop() {
    this.show('files');
    void this.candidate.cancel();
  }
  protected createVersion() {
    if (!this.confirmVersion() || !this.checkedPlayback() || !this.candidate.current()) return;
    this.confirmVersion.set(false);
    return this.run('Verifying version', async () => {
      await this.candidate.saveVersion();
      this.pane.set('history');
      await this.session.history();
      this.notice.set('Version saved. Open Manage to select which version visitors see.');
    });
  }
  protected download() {
    return this.run('Preparing source', () => this.session.export());
  }
  protected pick(input: HTMLInputElement) {
    this.pending.set(input.files?.item(0) ?? null);
    input.value = '';
  }
  protected replace() {
    const source = this.pending();
    if (!source || this.busy()) return;
    this.pending.set(null);
    if (this.draft.state() === 'conflict') return;
    return this.run('Restoring project', async () => {
      this.stop();
      if (typeof source === 'string') await this.session.example(source);
      else if (source instanceof File) await this.session.import(source);
      else await this.session.restore(source);
      if (this.draft.state() === 'saved')
        this.notice.set('Project restored. The published version is unchanged.');
    });
  }
}
