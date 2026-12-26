// Serve the built SPA on loopback. APIs must be supplied by each test's page.route.
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { extname, join } from 'node:path';

const dist = process.env.BROWSER_DIST || '../../spa/ayrport/dist/ayrport/browser';
const index = await readFile(join(dist, 'index.html'));
const types = new Map(Object.entries({
  '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2',
  '.png': 'image/png', '.svg': 'image/svg+xml', '.ico': 'image/x-icon',
}));

createServer(async (req, res) => {
  const path = new URL(req.url || '/', 'http://localhost').pathname;
  const mime = types.get(extname(path));
  if (mime && /^\/[\w./-]+$/.test(path) && !path.includes('..')) {
    const asset = await readFile(join(dist, path)).catch(() => null);
    if (asset) return res.writeHead(200, { 'Content-Type': mime }).end(asset);
  } else if (!path.startsWith('/api/')) {
    return res.writeHead(200, { 'Content-Type': 'text/html' }).end(index);
  }
  res.writeHead(404).end();
}).listen(Number(process.env.BROWSER_PORT || '18074'), '127.0.0.1');
