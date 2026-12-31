/**
 * Test helpers for works. Not imported by application code.
 */
import { expect, vi } from 'vitest';
import type { Launch } from './launch';

export const testLaunch: Launch = {
  launchId: '0f8fad5b-d9cb-469f-a165-70867728950e',
  releaseId: 'release-1',
  clean: 'https://start.works.example.net/__ayr/clean-1',
  address: 'https://g-l0123.works.example.net/__ayr/key/open#ticket=once',
  origin: 'https://g-l0123.works.example.net',
  expiresAt: '2030-01-01T00:00:00Z',
  entry: 'index.html',
  chapter: null,
  bytes: 1000,
  canSave: true,
  preview: null,
  contents: {
    id: 'org.example.test',
    version: '1.0.0',
    fingerprint: 'sha256-test',
    title: 'Test game',
    language: 'en',
    action: 'play',
    uses: ['saves', 'scores', 'achievements'],
    boards: [{ id: 'points', order: 'highest' }],
    achievements: [{ id: 'first', title: 'First steps' }],
  },
};

type Answer = { id: number; result?: unknown; error?: { code: string } };

/** The other side of a work's frame, whose addresses a test never opens: it lets itself in, greets and asks. */
export class TestWork {
  /** The addresses that the frame was led to. */
  readonly addresses: string[] = [];
  readonly events: { event: string; with: Record<string, unknown> }[] = [];
  welcome?: Record<string, unknown>;
  /** Whether it says that everything is saved when it is closed. */
  answersClosing = true;
  private port?: MessagePort;
  private asked = 0;
  private readonly open = new Map<number, (answer: Answer) => void>();
  private readonly window: Window;
  private origin = testLaunch.origin;

  constructor(readonly frame: HTMLIFrameElement) {
    this.window = {
      location: { replace: (address: string) => this.addresses.push(address) },
      postMessage: (welcome: Record<string, unknown>, { transfer }: { transfer: MessagePort[] }) =>
        this.greeted(welcome, transfer[0]),
    } as unknown as Window;
    Object.defineProperty(frame, 'contentWindow', { value: this.window, configurable: true });
    Object.defineProperty(frame, 'contentDocument', { value: null, configurable: true });
  }

  /** Whatever a page in the frame posts to the page around it. */
  post(data: unknown, { origin = this.origin, source = this.window } = {}): void {
    window.dispatchEvent(new MessageEvent('message', { source, origin, data }));
  }

  loaded(): void {
    this.frame.dispatchEvent(new Event('load'));
  }

  /** Ayrport's page before a start is over. */
  async cleaned(): Promise<void> {
    await vi.waitFor(() => expect(this.addresses.at(-1)).toContain('/__ayr/clean'));
    this.post({ ayrport: 'clean' }, { origin: new URL(testLaunch.clean).origin });
    this.loaded();
    await vi.waitFor(() => expect(this.addresses.at(-1)).not.toContain('/__ayr/clean'));
  }

  /** The page that lets the frame in answers. */
  async letIn(): Promise<void> {
    await this.cleaned();
    expect(this.addresses.at(-1)).toContain('/__ayr/key/open');
    this.post({ ayrport: 'open' });
    this.loaded();
  }

  /** Then the work's own page loads and greets. */
  async start({ origin }: Pick<Launch, 'origin'> = testLaunch): Promise<void> {
    this.origin = origin;
    await this.letIn();
    await vi.waitFor(() => expect(this.addresses.at(-1)).not.toContain('/__ayr/'));
    this.post({ ayr: 'hello', versions: [1] });
    this.loaded();
  }

  /** Says something, and is done when the page has heard it. */
  async say(event: string, about?: object): Promise<void> {
    this.port!.postMessage({ event, ...(about && { with: about }) });
    await this.ask('nothing.here');
  }

  /** The answer's result, or its error. */
  ask(request: string, given?: object): Promise<unknown> {
    const id = ++this.asked;
    return new Promise((done) => {
      this.open.set(id, ({ result, error }) => done(error ? { error: error.code } : result));
      this.port!.postMessage({ id, request, ...(given && { with: given }) });
    });
  }

  private greeted(welcome: Record<string, unknown>, port: MessagePort): void {
    this.welcome = welcome;
    this.port = port;
    port.onmessage = ({ data }) => {
      if ('event' in data) {
        this.events.push(data);
        if (data.event === 'closing' && this.answersClosing) port.postMessage({ event: 'closed' });
      } else {
        this.open.get(data.id)?.(data);
        this.open.delete(data.id);
      }
    };
  }
}
