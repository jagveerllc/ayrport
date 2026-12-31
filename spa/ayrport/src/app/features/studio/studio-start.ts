/** Transient Angular navigation info. Never put a note in history.state or the URL. */
export class StudioStart {
  constructor(
    private readonly author: string | null | undefined,
    private readonly work: string,
    private brief: string
  ) {}

  takeBrief(author: string | null | undefined, work: string | null): string {
    if (!author || author !== this.author || work !== this.work) return '';
    const text = this.brief;
    this.brief = '';
    return text;
  }
}
