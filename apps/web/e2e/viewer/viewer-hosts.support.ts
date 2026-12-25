import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const answer = JSON.parse(readFileSync(resolve(__dirname, 'report-response.json'), 'utf8')) as {
  prefix: string;
  headers: Record<string, string>;
};

/** A document of the content origin, served the way the content host serves a stored report. */
export interface Served {
  body: Buffer;
  /** Whether the host's headers confine it; the control runs turn this off to show an attempt works. */
  confined: boolean;
  /** The origin allowed to frame it. */
  frameAncestor: string;
}

export interface Hosts {
  /** The application's origin, `localhost`. */
  app: string;
  /** The content origin, `127.0.0.1`. */
  content: string;
  /** A third origin a hostile report tries to reach. */
  collector: string;
  /** Requests the collector and the app's `/session` received. */
  hits: string[];
  documents: Map<string, Served>;
  pages: Map<string, string>;
  close(): Promise<void>;
}

const GIF = Buffer.from('R0lGODlhAQABAAAAACwAAAAAAQABAAACAkQBADs=', 'base64');

async function listen(server: Server, host: string): Promise<number> {
  await new Promise<void>((ready) => server.listen(0, host, ready));
  return (server.address() as AddressInfo).port;
}

function send(response: ServerResponse, status: number, type: string, body: string | Buffer): void {
  response.writeHead(status, { 'content-type': type, 'access-control-allow-origin': '*' });
  response.end(body);
}

function serveDocument(served: Served, response: ServerResponse): void {
  const body = Buffer.concat([Buffer.from(answer.prefix), served.body]);
  const headers = served.confined
    ? Object.fromEntries(
        Object.entries(answer.headers).map(([name, value]) => [
          name,
          value.replace('{app_origin}', served.frameAncestor),
        ]),
      )
    : { 'Content-Type': 'text/html; charset=utf-8' };
  response.writeHead(200, { ...headers, 'Content-Length': body.length });
  response.end(body);
}

export async function startHosts(): Promise<Hosts> {
  const hits: string[] = [];
  const documents = new Map<string, Served>();
  const pages = new Map<string, string>();

  const content = createServer((request: IncomingMessage, response: ServerResponse) => {
    const path = new URL(request.url ?? '/', 'http://content').pathname;
    const served = documents.get(path);
    if (served) {
      serveDocument(served, response);
    } else if (path === '/sw.js') {
      send(response, 200, 'text/javascript', '');
    } else if (pages.has(path)) {
      send(response, 200, 'text/html; charset=utf-8', pages.get(path) ?? '');
    } else {
      send(response, 404, 'text/plain', '');
    }
  });

  const app = createServer((request, response) => {
    const path = new URL(request.url ?? '/', 'http://app').pathname;
    if (path === '/session') {
      hits.push(`app ${path} ${request.headers.cookie ?? ''}`);
      send(response, 200, 'text/plain', 'session');
    } else {
      response.setHeader('set-cookie', 'evidgate_session=app-secret; Path=/; SameSite=Lax');
      send(response, 200, 'text/html; charset=utf-8', pages.get(path) ?? '<h1>app</h1>');
    }
  });

  const collector = createServer((request, response) => {
    // The favicon is the browser's own request, possibly late from the page an earlier test opened.
    if (request.url !== '/favicon.ico') {
      hits.push(`collector ${request.method} ${request.url}`);
    }
    send(response, 200, request.url?.endsWith('.gif') ? 'image/gif' : 'text/html', GIF);
  });
  collector.on('upgrade', (request, socket) => {
    hits.push(`collector upgrade ${request.url}`);
    const accept = createHash('sha1')
      .update(`${request.headers['sec-websocket-key']}258EAFA5-E914-47DA-95CA-C5AB0DC85B11`)
      .digest('base64');
    // An upgraded socket is no longer the server's to close, so it is destroyed once the answer is out.
    socket.end(
      `HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`,
      () => socket.destroy(),
    );
  });

  const contentPort = await listen(content, '127.0.0.1');
  const appPort = await listen(app, 'localhost');
  const collectorPort = await listen(collector, 'localhost');

  return {
    app: `http://localhost:${appPort}`,
    content: `http://127.0.0.1:${contentPort}`,
    collector: `http://localhost:${collectorPort}`,
    hits,
    documents,
    pages,
    close: async () => {
      for (const server of [content, app, collector]) {
        const closed = new Promise((done) => server.close(done));
        server.closeAllConnections();
        await closed;
      }
    },
  };
}

/** Runs the sample suite and returns the bytes of the HTML report Playwright wrote. */
export function realPlaywrightReport(): Buffer {
  const directory = mkdtempSync(join(tmpdir(), 'evidgate-viewer-report-'));
  try {
    try {
      execFileSync(
        process.execPath,
        [
          require.resolve('@playwright/test/cli'),
          'test',
          '-c',
          resolve(__dirname, 'sample/sample.config.ts'),
        ],
        {
          env: {
            ...process.env,
            SAMPLE_REPORT: join(directory, 'report'),
            SAMPLE_RESULTS: join(directory, 'results'),
          },
          stdio: 'pipe',
        },
      );
    } catch {
      // One sample test fails on purpose, so the run exits with 1; a missing report fails the read below.
    }
    return readFileSync(join(directory, 'report', 'index.html'));
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }
}
