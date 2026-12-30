// An assistant that a person connected (docs/agents.md), as its client talks to the MCP server: with an API key, because
// the browser's sign-in belongs to the chatbot.
import type { Api } from './api.ts';
import { APP } from './env.ts';
import { unique } from './games.ts';

/** What the save tools and ayrport_upload_status answer. */
export type Saved = {
  titleId: string;
  uploadId: string;
  status: 'Waiting' | 'Pending' | 'Processing' | 'Ready' | 'Failed';
  releaseId: string | null;
  previewUrl: string | null;
  problem: string | null;
  missingFiles: { index: number; kind: string; role: string | null; description: string | null }[] | null;
  upload: { page: string; address: string; key: string; command: string } | null;
};
export type ToolResult<T> = { isError?: boolean; content: { text: string }[]; structuredContent: T };

export class Assistant {
  private readonly key: string;

  private constructor(key: string) {
    this.key = key;
  }

  /** Connects one to the person's Personal workspace with the requested scopes. */
  static async of(person: Api, scopes = ['ayrport.read', 'ayrport.write', 'ayrport.publish']): Promise<Assistant> {
    const { slug } = await person.personal();
    const { secret } = await person.post<{ secret: string }>(`/workspaces/${slug}/api-keys`, {
      name: unique('assistant'), scopes,
    });
    return new Assistant(secret);
  }

  async send<T>(method: string, params: object): Promise<T> {
    const answer = await fetch(`${APP}/mcp`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${this.key}`, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
      body: JSON.stringify({ jsonrpc: '2.0', id: 1, method, params }),
    });
    const text = await answer.text();
    const message = JSON.parse(text.match(/^data: (.*)$/m)?.[1] ?? text) as { result?: T };
    if (!message.result) throw new Error(`${method} → ${answer.status} ${text.slice(0, 500)}`);
    return message.result;
  }

  /** The whole answer of a tool that must succeed, as a chat hands it to its widget. */
  async call<T = Saved>(name: string, args: object): Promise<ToolResult<T>> {
    const result = await this.send<ToolResult<T>>('tools/call', { name, arguments: args });
    if (result.isError) throw new Error(`${name}: ${result.content[0]?.text}`);
    return result;
  }

  tool = async <T = Saved>(name: string, args: object) => (await this.call<T>(name, args)).structuredContent;

  /** Asks until Ayrport has checked the version, as an assistant does. */
  async ready({ titleId, uploadId }: Saved): Promise<Saved> {
    const until = Date.now() + 120_000;
    for (;;) {
      const saved = await this.tool('ayrport_upload_status', { titleId, uploadId });
      if (saved.status === 'Ready') return saved;
      if (saved.status === 'Failed' || Date.now() > until) throw new Error(`the version is ${saved.status}: ${saved.problem}`);
      await new Promise((resolve) => setTimeout(resolve, 1000));
    }
  }

  async publish(saved: Saved): Promise<void> {
    const { title: { stateToken } } = await this.tool<{ title: { stateToken: string } }>('ayrport_title', { titleId: saved.titleId });
    await this.tool('ayrport_publish', { titleId: saved.titleId, stateToken, releaseId: saved.releaseId, audience: 'Public' });
  }
}
