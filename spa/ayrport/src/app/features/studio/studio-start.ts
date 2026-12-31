/** Transient Angular navigation info. Never put a file or a note in history.state or the URL. */
export class StudioStart {
  constructor(
    private readonly author: string | null | undefined,
    private readonly work: string,
    private brief: string,
    private zip: File | null
  ) {}

  takeBrief(author: string | null | undefined, work: string | null): string {
    if (!author || author !== this.author || work !== this.work) return '';
    const text = this.brief;
    this.brief = '';
    return text;
  }

  takeZip(author: string | null | undefined, base: string): File | null {
    if (
      !author ||
      author !== this.author ||
      !base.endsWith('/works/' + encodeURIComponent(this.work))
    )
      return null;
    const file = this.zip;
    this.zip = null;
    return file;
  }
}

export function zipProblem(file: File): string {
  return !file.name.toLowerCase().endsWith('.zip') || !file.size || file.size > 256 * 1024 * 1024
    ? 'Choose a nonempty ZIP under 256 MiB. Your workspace may have a lower limit.'
    : '';
}
