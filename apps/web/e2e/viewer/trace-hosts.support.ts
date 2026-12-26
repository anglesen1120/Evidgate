import { execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { mkdtempSync, readdirSync, readFileSync, rmSync } from 'node:fs';
import { createServer, type IncomingMessage, type Server, type ServerResponse } from 'node:http';
import { createRequire } from 'node:module';
import type { AddressInfo } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, extname, join, resolve } from 'node:path';

const pinned = JSON.parse(readFileSync(resolve(__dirname, 'trace-response.json'), 'utf8')) as {
  headers: Record<string, string>;
  files: string[];
  trace: Record<string, string>;
};

/** The viewer of the pinned package, the folder the API embeds. */
const VIEWER = join(
  dirname(require.resolve('playwright-core/package.json')),
  'lib/vite/traceViewer',
);

/** Ours, served where the pages look for the viewer's worker; it runs the packaged one, served beside it. */
const WORKER: Record<string, string> = {
  '/sw.bundle.js': resolve(__dirname, '../../../../src/Evidgate.Api/Viewer/trace-sw.js'),
  '/sw.pinned.js': join(VIEWER, 'sw.bundle.js'),
};

const BASE = 'traces.localhost';

/** The content token of every address `open` builds, distinct enough to be searched for in what leaves. */
export const CONTENT_TOKEN = 'secret-content-token';

const TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.ttf': 'font/ttf',
  '.svg': 'image/svg+xml',
  '.webmanifest': 'application/manifest+json',
};

export interface TraceHosts {
  /** A fresh viewer origin, one name below the base host like the one an artifact gets. */
  viewerOrigin(): string;
  /** The content origin, `127.0.0.1`. */
  content: string;
  /** A third origin a hostile trace tries to reach. */
  collector: string;
  /** Requests the collector received. */
  hits: string[];
  /** Reads of a trace the content host answered, as `method range`. */
  reads: string[];
  /** Puts a trace on the content host and returns the address the viewer of `origin` is opened at. */
  open(origin: string, trace: Buffer): string;
  /** Rewrites the viewer's policy; the relaxation proofs take one source out with it. */
  policy: (policy: string) => string;
  /** Rewrites our worker script, for the proofs that take one source out of the snapshot policy. */
  worker: (source: string) => string;
  close(): Promise<void>;
}

async function listen(server: Server, host: string): Promise<number> {
  await new Promise<void>((ready) => server.listen(0, host, ready));
  return (server.address() as AddressInfo).port;
}

function notFound(response: ServerResponse): void {
  response.writeHead(404);
  response.end();
}

export async function startTraceHosts(): Promise<TraceHosts> {
  const hits: string[] = [];
  const reads: string[] = [];
  const traces = new Map<string, { body: Buffer; viewer: string }>();
  let contentOrigin = '';

  const viewer = createServer((request: IncomingMessage, response: ServerResponse) => {
    const path = new URL(request.url ?? '/', 'http://viewer').pathname;
    const name = (request.headers.host ?? '').split(':')[0] ?? '';
    const label = name.endsWith(`.${BASE}`) ? name.slice(0, -BASE.length - 1) : '';
    if (!/^[0-9a-f]{32}$/.test(label) || !pinned.files.includes(path)) {
      notFound(response);
      return;
    }
    const policy = pinned.headers['Content-Security-Policy']!.replace(
      '{content_origin}',
      contentOrigin,
    );
    response.writeHead(200, {
      ...pinned.headers,
      'Content-Security-Policy': hosts.policy(policy),
      'Content-Type': TYPES[extname(path)] ?? 'text/plain; charset=utf-8',
    });
    const body = readFileSync(WORKER[path] ?? join(VIEWER, path));
    response.end(path === '/sw.bundle.js' ? hosts.worker(body.toString()) : body);
  });

  const content = createServer((request, response) => {
    const served = traces.get(new URL(request.url ?? '/', 'http://content').pathname);
    if (!served) {
      notFound(response);
      return;
    }
    reads.push(`${request.method} ${request.headers.range ?? 'whole'}`);
    const headers: Record<string, string | number> = {
      ...pinned.trace,
      'Content-Length': served.body.length,
    };
    if (request.headers.origin === served.viewer) {
      headers['Access-Control-Allow-Origin'] = served.viewer;
    } else {
      delete headers['Access-Control-Allow-Origin'];
    }
    response.writeHead(200, headers);
    response.end(served.body);
  });

  const collector = createServer((request, response) => {
    if (request.url !== '/favicon.ico') {
      hits.push(`${request.method} ${request.url}`);
    }
    response.writeHead(200, { 'access-control-allow-origin': '*', 'content-type': 'text/html' });
    response.end('<h1>collector</h1>');
  });

  const viewerPort = await listen(viewer, '127.0.0.1');
  contentOrigin = `http://127.0.0.1:${await listen(content, '127.0.0.1')}`;
  const collectorPort = await listen(collector, 'localhost');

  const hosts: TraceHosts = {
    viewerOrigin: () => `http://${randomBytes(16).toString('hex')}.${BASE}:${viewerPort}`,
    content: contentOrigin,
    collector: `http://localhost:${collectorPort}`,
    hits,
    reads,
    open: (origin, trace) => {
      const path = `/${randomBytes(16).toString('hex')}`;
      traces.set(path, { body: trace, viewer: origin });
      const address = `${contentOrigin}${path}?t=${CONTENT_TOKEN}`;
      return `${origin}/index.html?trace=${encodeURIComponent(address)}`;
    },
    policy: (policy) => policy,
    worker: (source) => source,
    close: async () => {
      for (const server of [viewer, content, collector]) {
        const closed = new Promise((done) => server.close(done));
        server.closeAllConnections();
        await closed;
      }
    },
  };
  return hosts;
}

/** Runs the failing sample test and returns the bytes of the trace Playwright wrote. */
export function realPlaywrightTrace(shop: string): Buffer {
  const directory = mkdtempSync(join(tmpdir(), 'evidgate-viewer-trace-'));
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
            SAMPLE_MATCH: 'trace.run.ts',
            SAMPLE_SHOP: shop,
            SAMPLE_REPORT: join(directory, 'report'),
            SAMPLE_RESULTS: join(directory, 'results'),
          },
          stdio: 'pipe',
        },
      );
    } catch {
      // The sample test fails on purpose; a missing trace fails the read below.
    }
    const results = join(directory, 'results');
    const [test] = readdirSync(results).filter((name) => name.startsWith('trace.run'));
    return readFileSync(join(results, test!, 'trace.zip'));
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }
}

/** The part of `yazl` this file uses, which the pinned package bundles. */
interface Zip {
  addBuffer(content: Buffer, name: string): void;
  end(): void;
  outputStream: NodeJS.ReadableStream;
}

/**
 * A file inside a crafted trace. With a `url` or a `mimeType` a recorded request names it, as the network log does;
 * with an `attachment` type the action lists it as an attachment of that type, whatever its bytes are.
 */
export interface CraftedFile {
  name: string;
  body: string;
  url?: string;
  mimeType?: string;
  status?: number;
  headers?: Record<string, string>;
  attachment?: string;
}

/**
 * A trace an uploader wrote by hand, not by Playwright's recorder: one action whose snapshot is the given body. The
 * recorder strips scripts and handlers when it records, so only a hand-written file says what the viewer itself does.
 */
export async function craftedTrace(
  body: unknown[],
  frameUrl = 'http://shop.test/',
  head: unknown[] = [],
  files: readonly CraftedFile[] = [],
): Promise<Buffer> {
  const { yazl } = createRequire(__filename)('playwright-core/lib/utilsBundle') as {
    yazl: { ZipFile: new () => Zip };
  };
  const viewport = { width: 1280, height: 720 };
  const events = [
    {
      version: 10,
      type: 'context-options',
      origin: 'library',
      browserName: 'chromium',
      options: { viewport },
      platform: 'linux',
      wallTime: 1,
      monotonicTime: 1,
      sdkLanguage: 'javascript',
    },
    {
      type: 'before',
      callId: 'call@1',
      startTime: 2,
      class: 'Frame',
      method: 'setContent',
      params: {},
    },
    {
      type: 'frame-snapshot',
      snapshot: {
        callId: 'call@1',
        phase: 'after',
        pageId: 'page@1',
        frameId: 'frame@1',
        frameUrl,
        html: ['HTML', {}, ['HEAD', {}, ...head], ['BODY', {}, ...body]],
        viewport,
        timestamp: 3,
        wallTime: 3,
        resourceOverrides: [],
        isMainFrame: true,
      },
    },
    {
      type: 'after',
      callId: 'call@1',
      endTime: 4,
      attachments: files
        .filter((file) => file.attachment !== undefined)
        .map((file) => ({
          name: file.name,
          contentType: file.attachment,
          file: `resources/${file.name}`,
        })),
    },
  ];
  const requests = files
    .filter((file) => file.url ?? file.mimeType)
    .map((file) => ({
      type: 'resource-snapshot',
      snapshot: {
        _frameref: 'frame@1',
        _monotonicTime: 1,
        startedDateTime: new Date(1).toISOString(),
        time: 1,
        request: {
          method: 'GET',
          url: file.url ?? `http://shop.test/${file.name}`,
          headers: [],
        },
        response: {
          status: file.status ?? 200,
          statusText: '',
          headers: Object.entries(file.headers ?? {}).map(([name, value]) => ({ name, value })),
          content: {
            size: file.body.length,
            mimeType: file.mimeType ?? 'x-unknown',
            _file: `resources/${file.name}`,
          },
        },
      },
    }));
  const lines = (records: object[]) =>
    Buffer.from(records.map((record) => JSON.stringify(record)).join('\n'));
  const zip = new yazl.ZipFile();
  zip.addBuffer(lines(events), 'trace.trace');
  zip.addBuffer(lines(requests), 'trace.network');
  for (const file of files) {
    zip.addBuffer(Buffer.from(file.body), `resources/${file.name}`);
  }
  zip.end();
  const chunks: Buffer[] = [];
  for await (const chunk of zip.outputStream) {
    chunks.push(chunk as Buffer);
  }
  return Buffer.concat(chunks);
}
