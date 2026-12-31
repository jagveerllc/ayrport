import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  Component,
  DestroyRef,
  computed,
  inject,
  type OnInit,
  input,
  linkedSignal,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { inlineErrors } from '@jagveerllc/platform/http';
import { firstValueFrom, type Observable } from 'rxjs';
import { sha256 } from '@/shared/utils/sha256';
import { withFile } from './contents';
import { putFile } from './project';
import type { ProjectSession } from './project-session';

interface Offer {
  enabled: boolean;
  notice: string;
  model: string;
  disclosure: string;
  maxCostMicros: number;
  voices?: string[];
  languages?: string[];
}
type Operation = 'image' | 'audio' | 'voice';
interface Job {
  id: string;
  operation: Operation;
  model: string;
  notice: string;
  state: string;
  chargePending: boolean;
  candidateSha256?: string;
}
interface Page {
  capability: Offer;
  voice: Offer;
  audio: Offer;
  jobs: Job[];
  hasMore: boolean;
}
interface Preview {
  job: Job;
  url: string;
  hash: string;
  path: string;
}

@Component({
  selector: 'ayrport-media-jobs',
  templateUrl: './media-jobs.html',
})
export class ArtifactMediaJobs implements OnInit {
  readonly session = input.required<ProjectSession>();
  readonly disabled = input(false);
  private readonly http = inject(HttpClient);
  private readonly destroy = inject(DestroyRef);
  private readonly base = computed(() => this.session().base + '/media-jobs');
  protected readonly page = signal<Page | null>(null);
  protected readonly index = signal(1);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly message = signal('');
  protected readonly preview = signal<Preview | null>(null);
  protected readonly choices = computed(() => {
    const page = this.page();
    if (!page) return [];
    return (
      [
        { operation: 'image', label: 'Image', offer: page.capability },
        { operation: 'audio', label: 'Instrumental clip', offer: page.audio },
        { operation: 'voice', label: 'Narration', offer: page.voice },
      ] as const
    ).filter((x) => x.offer.enabled);
  });
  protected readonly operation = linkedSignal<Operation>(
    () => this.choices()[0]?.operation ?? 'image'
  );
  protected readonly offer = computed(
    () => this.choices().find((x) => x.operation === this.operation())?.offer
  );
  protected readonly prompt = linkedSignal({ source: this.offer, computation: () => '' });
  protected readonly voice = linkedSignal(() => this.offer()?.voices?.[0] ?? '');
  protected readonly language = linkedSignal(() => this.offer()?.languages?.[0] ?? '');
  protected readonly approved = linkedSignal({
    source: () => [this.offer(), this.prompt(), this.voice(), this.language(), this.operation()],
    computation: () => false,
  });
  protected readonly matches = computed(() => {
    if (this.operation() !== 'voice') return true;
    return (
      this.session().draft.state() === 'saved' &&
      !!this.session()
        .project()
        ?.files.some(
          (f) =>
            'text' in f &&
            /\.(txt|md)$/i.test(f.path) &&
            f.text.split(/\r\n?|\n/).includes(this.prompt())
        )
    );
  });
  protected readonly valid = computed(
    () => !!this.prompt().trim() && this.prompt().length <= 800 && this.matches()
  );

  constructor() {
    this.destroy.onDestroy(() => this.close());
  }
  ngOnInit() {
    void this.refresh();
  }
  private read<T>(result: Observable<T>) {
    return firstValueFrom(result.pipe(takeUntilDestroyed(this.destroy)));
  }
  protected close() {
    const previous = this.preview();
    if (previous) URL.revokeObjectURL(previous.url);
    this.preview.set(null);
  }
  private async run(task: () => Promise<void>) {
    if (this.busy() || this.disabled() || this.destroy.destroyed) return;
    this.error.set('');
    this.message.set('');
    this.busy.set(true);
    try {
      await task();
    } catch (e) {
      this.close();
      this.approved.set(false);
      this.error.set(
        e instanceof HttpErrorResponse && e.status === 429
          ? 'Allowance unavailable. Check pending charges before requesting another asset.'
          : 'Could not finish. Refresh jobs and review the draft and terms before trying again.'
      );
    } finally {
      this.busy.set(false);
    }
  }
  private async load(index: number) {
    this.close();
    this.approved.set(false);
    if (this.destroy.destroyed) return;
    const page = await this.read(
      this.http.get<Page>(this.base() + '?page=' + index, inlineErrors())
    );
    this.page.set(page);
    this.index.set(index);
  }
  protected refresh(index = this.index()) {
    return this.run(() => this.load(index));
  }
  protected queue() {
    const offer = this.offer();
    if (!offer || !this.valid() || !this.approved()) return;
    const operation = this.operation();
    this.approved.set(false);
    return this.run(async () => {
      await this.read(
        this.http.post(
          this.base(),
          {
            requestId: crypto.randomUUID(),
            operation,
            notice: offer.notice,
            approved: true,
            rights: true,
            prompt: this.prompt(),
            ...(operation === 'voice'
              ? { voice: this.voice(), language: this.language(), pace: 1 }
              : {}),
          },
          inlineErrors()
        )
      );
      await this.load(1);
      this.message.set('Requested. Refresh jobs to check progress.');
    });
  }
  private url(job: Job) {
    return this.base() + '/' + encodeURIComponent(job.id);
  }
  protected cancel(job: Job) {
    return this.run(async () => {
      await this.read(this.http.post(this.url(job) + '/cancel', null, inlineErrors()));
      await this.load(this.index());
    });
  }
  private async result(job: Job) {
    const blob = await this.read(
      this.http.get(this.url(job) + '/result', { ...inlineErrors(), responseType: 'blob' })
    );
    const clip = job.operation === 'voice' || job.operation === 'audio';
    if (
      !blob.size ||
      blob.size > 4 * 1024 * 1024 ||
      blob.type !== (clip ? 'audio/wav' : 'image/png')
    )
      throw new Error();
    const hash = await sha256(blob);
    if (clip && hash !== job.candidateSha256) throw new Error();
    return { blob, hash, ext: clip ? 'wav' : 'png' };
  }
  protected review(job: Job) {
    return this.run(async () => {
      this.close();
      const { blob, hash, ext } = await this.result(job);
      if (this.destroy.destroyed || this.session().expired()) return;
      const path = 'assets/' + job.operation + '-' + hash.slice(0, 12) + '.' + ext;
      this.preview.set({ job, path, hash, url: URL.createObjectURL(blob) });
    });
  }
  protected add() {
    const preview = this.preview();
    if (!preview) return;
    const { job, path, hash } = preview;
    const session = this.session();
    const draft = session.project();
    return this.run(async () => {
      if (
        !draft ||
        session.draft.state() !== 'saved' ||
        draft.files.some((f) => f.path.toLowerCase() === path)
      ) {
        this.error.set('Save the draft and check for an existing asset with this name.');
        return;
      }
      const project = putFile(draft, { path, sha256: hash });
      if (job.state === 'ready') {
        const decision = await this.read(
          this.http.post<Job>(this.url(job) + '/accept', null, inlineErrors())
        );
        if (decision.id !== job.id || decision.state !== 'accepted') throw new Error();
      }
      // Fetch again to recheck permission, disclosure and the narration transcript on insertion.
      if (this.destroy.destroyed) return;
      const result = await this.result(job);
      if (this.destroy.destroyed) return;
      if (
        this.disabled() ||
        this.session() !== session ||
        session.project() !== draft ||
        session.draft.state() !== 'saved' ||
        result.hash !== hash
      )
        throw new Error();
      session.edit({ project, attachments: new Map([[hash, result.blob]]) });
      // LIST-13: the file says that a model made it.
      session.write((list) =>
        withFile(list, path, { digitalSourceType: 'trainedAlgorithmicMedia' })
      );
      this.close();
      this.page.update(
        (page) =>
          page && {
            ...page,
            jobs: page.jobs.map((x) => (x.id === job.id ? { ...x, state: 'accepted' } : x)),
          }
      );
      this.message.set('Added ' + path + ' locally. Check the draft save status before sharing.');
    });
  }
}
