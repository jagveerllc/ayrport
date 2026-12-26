/** How long a round has been played, without the time it stood still. Tenths of a second, as it is shown and shared. */
export class RoundClock {
  private played = 0;
  private since: number | null = null;

  get seconds(): number {
    const running = this.since === null ? 0 : performance.now() - this.since;
    return Math.max(1, Math.round((this.played + running) / 100)) / 10;
  }

  reset(running: boolean): void {
    this.played = 0;
    this.since = running ? performance.now() : null;
  }

  run(running: boolean): void {
    if (running === (this.since !== null)) return;
    if (this.since !== null) this.played += performance.now() - this.since;
    this.since = running ? performance.now() : null;
  }
}
