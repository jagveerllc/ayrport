// Plain HTTP to the stack, for what fetch can't do: choose the Host header (a game origin, a wrong host) and send or
// read cookies as they are. Every request goes to nginx on 127.0.0.1:HTTP_PORT, as the browser's would.
import http from 'node:http';
import { HTTP_PORT } from './env.ts';

export type RawResponse = { status: number; headers: http.IncomingHttpHeaders; body: Buffer; text: string };

export type RawRequest = {
  method?: string;
  /** An absolute URL; its host and port become the Host header unless `host` is given. */
  url: string;
  /** Sent as the Host header instead of the URL's. */
  host?: string;
  headers?: Record<string, string>;
  body?: string | Buffer;
};

export function raw(request: RawRequest): Promise<RawResponse> {
  const url = new URL(request.url);
  const headers: Record<string, string> = { ...request.headers, Host: request.host ?? url.host };
  if (request.body !== undefined) headers['Content-Length'] = String(Buffer.byteLength(request.body));
  return new Promise((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port: HTTP_PORT, method: request.method ?? 'GET', path: url.pathname + url.search, headers, setHost: false },
      (res) => {
        const chunks: Buffer[] = [];
        res.on('data', (chunk: Buffer) => chunks.push(chunk));
        res.on('end', () => {
          const body = Buffer.concat(chunks);
          resolve({ status: res.statusCode ?? 0, headers: res.headers, body, text: body.toString('utf8') });
        });
        res.on('error', reject);
      }
    );
    req.on('error', reject);
    if (request.body !== undefined) req.write(request.body);
    req.end();
  });
}

/** The `name=value` pairs of a response's Set-Cookie headers. */
export function setCookies(response: RawResponse): string[] {
  return (response.headers['set-cookie'] ?? []).map((cookie) => cookie.split(';')[0]!);
}
