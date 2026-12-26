/** Where a script of the game failed (`ScriptError` of the API). Never its text. */
export interface ScriptError {
  type: string;
  file: string;
  line: number;
  column: number;
}

/** What `POST /api/games/{id}/launches/{launchId}/report` takes: the totals so far, and only new errors. */
export interface PlayReportBody {
  source: string;
  device: 'phone' | 'tablet' | 'computer';
  loadMilliseconds?: number;
  seconds: number;
  errors?: ScriptError[];
}

/** The API's limits (`ReportPlayCommand`). */
const MAX_LOAD_MILLISECONDS = 600_000;
const MAX_SECONDS = 12 * 60 * 60;
const MAX_ERRORS = 10;

/** A long play is reported on the way, because its session can be over before the player leaves. */
const EVERY = 10 * 60_000;

function deviceOf(view: Window): PlayReportBody['device'] {
  if (!view.matchMedia?.('(pointer: coarse)').matches) return 'computer';
  return Math.min(view.screen.width, view.screen.height) < 600 ? 'phone' : 'tablet';
}

/**
 * What a creator's statistics get to know about one play: how the player came, what they play on, how long the game took
 * to load, how long it was on the screen, and where its scripts failed. It goes out when the game is ready, whenever the
 * page is put away, and at the end.
 */
export class PlayReport {
  private readonly opened = performance.now();
  private readonly device: PlayReportBody['device'];
  private readonly timer: number;
  private readonly seen = new Set<string>();
  private errors: ScriptError[] = [];
  private loadMilliseconds?: number;
  private shownSince: number | null;
  private shown = 0;

  constructor(
    private readonly view: Window,
    private readonly source: string,
    private readonly send: (body: PlayReportBody) => void
  ) {
    this.device = deviceOf(view);
    this.shownSince = view.document.hidden ? null : this.opened;
    view.document.addEventListener('visibilitychange', this.visibility);
    this.timer = view.setInterval(() => this.report(), EVERY);
  }

  ready(): void {
    const elapsed = Math.round(performance.now() - this.opened);
    if (elapsed >= 0 && elapsed <= MAX_LOAD_MILLISECONDS) this.loadMilliseconds = elapsed;
    this.report();
  }

  failed(error: ScriptError): void {
    const key = JSON.stringify(error);
    if (this.seen.size >= MAX_ERRORS || this.seen.has(key)) return;
    this.seen.add(key);
    this.errors.push(error);
  }

  close(): void {
    this.view.clearInterval(this.timer);
    this.view.document.removeEventListener('visibilitychange', this.visibility);
    this.report();
  }

  private readonly visibility = () => {
    if (this.view.document.hidden) {
      this.count();
      this.shownSince = null;
      this.report();
    } else this.shownSince = performance.now();
  };

  private count(): void {
    if (this.shownSince === null) return;
    const now = performance.now();
    this.shown += now - this.shownSince;
    this.shownSince = now;
  }

  private report(): void {
    this.count();
    const { source, device, loadMilliseconds, errors } = this;
    this.errors = [];
    this.send({
      source,
      device,
      ...(loadMilliseconds === undefined ? {} : { loadMilliseconds }),
      seconds: Math.min(Math.round(this.shown / 1000), MAX_SECONDS),
      ...(errors.length ? { errors } : {}),
    });
  }
}
