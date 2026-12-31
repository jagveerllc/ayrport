/** Something small that this browser keeps about a title. Where it keeps nothing, as in some private windows, there is no note. */
export class Note {
  private readonly key: string;

  constructor(about: string, work: string) {
    this.key = `ayrport.${about}.${work}`;
  }

  read(): string | null {
    try {
      return localStorage.getItem(this.key);
    } catch {
      return null;
    }
  }

  write(text: string | null): void {
    try {
      if (text === null) localStorage.removeItem(this.key);
      else localStorage.setItem(this.key, text);
    } catch {
      return;
    }
  }
}
