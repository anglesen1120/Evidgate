// Local forward proxy that Chromium is launched with. Every connection — CONNECT tunnels
// (https, wss) and absolute-form plain HTTP requests, including redirect hops the context
// route cannot see — is checked against the origin policy and dialled at the pinned IP.
import {
  Agent,
  createServer,
  request as httpRequest,
  type IncomingMessage,
  type Server,
  type ServerResponse,
} from 'node:http';
import { connect, type Socket } from 'node:net';
import type { Duplex } from 'node:stream';

import { PolicyRefusal, type OriginPolicy } from './originPolicy.js';

export interface GuardProxy {
  /** `http://127.0.0.1:<port>` passed to Chromium's proxy option. */
  readonly server: string;
  /** Closes the listener and every open tunnel. */
  close(): Promise<void>;
}

interface Tracked {
  destroy(): void;
  once(event: 'close', listener: () => void): unknown;
}

export interface GuardProxyOptions {
  /** Test seam: opens the TCP connection to one validated address. */
  readonly connect?: typeof connect;
  /** How long one address may take to connect while another remains to try. */
  readonly attemptTimeoutMs?: number;
}

const ATTEMPT_TIMEOUT_MS = 2500;

interface ProxyContext {
  readonly policy: OriginPolicy;
  readonly onRefusal: () => void;
  readonly track: <T extends Tracked>(socket: T) => T;
  readonly dial: typeof connect;
  readonly attemptTimeoutMs: number;
}

interface RequestTarget {
  readonly host: string;
  readonly port: number;
  readonly path: string;
}

const refusedResponse = Buffer.from(
  'HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n',
);
const establishedResponse = 'HTTP/1.1 200 Connection Established\r\n\r\n';

const hopByHop: Readonly<Record<string, true>> = {
  'proxy-connection': true,
  'proxy-authorization': true,
  connection: true,
  'keep-alive': true,
  te: true,
  trailer: true,
  'transfer-encoding': true,
  upgrade: true,
};

/** Parses a CONNECT `host:port` authority; IPv6 literals keep their brackets. */
function splitAuthority(authority: string): { host: string; port: number } | undefined {
  const separator = authority.lastIndexOf(':');
  if (separator <= 0) {
    return undefined;
  }
  const host = authority.slice(0, separator);
  const port = Number(authority.slice(separator + 1));
  if (!Number.isInteger(port) || port < 1 || port > 65535 || host.length === 0) {
    return undefined;
  }
  return { host, port };
}

/** Target of an absolute-form proxy request (`http://host:port/path`). */
function requestTarget(request: IncomingMessage): RequestTarget | undefined {
  let url: URL;
  try {
    url = new URL(request.url ?? '');
  } catch {
    return undefined;
  }
  if (url.protocol !== 'http:' || url.hostname === '') {
    return undefined;
  }
  const port = url.port === '' ? 80 : Number(url.port);
  return { host: url.hostname, port, path: `${url.pathname}${url.search}` };
}

function stripHopByHop(
  headers: Record<string, string | string[] | undefined>,
): Record<string, string | string[] | undefined> {
  const kept = { ...headers };
  for (const name of Object.keys(kept)) {
    if (Object.hasOwn(hopByHop, name)) {
      delete kept[name];
    }
  }
  return kept;
}

function writeStatus(response: ServerResponse, status: 403 | 502): void {
  response.writeHead(status, { 'content-length': '0', connection: 'close' }).end();
}

function deny(ctx: ProxyContext, socket: Duplex): void {
  ctx.onRefusal();
  socket.end(refusedResponse);
}

/** `timeoutMs` bounds the attempt (it is destroyed past it); null leaves it to the caller. */
function dialOne(
  ctx: ProxyContext,
  address: string,
  port: number,
  timeoutMs: number | null,
): Promise<Socket> {
  return new Promise<Socket>((resolve, reject) => {
    const socket = ctx.track(ctx.dial({ host: address, port }));
    const timer =
      timeoutMs === null
        ? undefined
        : setTimeout(() => {
            socket.destroy();
            reject(new Error('connection attempt timed out'));
          }, timeoutMs);
    socket.once('connect', () => {
      clearTimeout(timer);
      resolve(socket);
    });
    socket.once('error', (error) => {
      clearTimeout(timer);
      reject(error);
    });
    socket.once('close', () => {
      clearTimeout(timer);
      reject(new Error('connection closed before connect'));
    });
  });
}

/**
 * Connects to the first validated address that accepts. A name such as `localhost` can
 * resolve to ::1 and 127.0.0.1 while the server listens on only one of them, or an address
 * can swallow packets: while another address remains, one attempt gets a short bound.
 */
async function dialValidated(ctx: ProxyContext, host: string, port: number): Promise<Socket> {
  const addresses = await ctx.policy.connectTargets(host, port);
  let failure: unknown;
  for (const [index, address] of addresses.entries()) {
    const last = index === addresses.length - 1;
    try {
      return await dialOne(ctx, address, port, last ? null : ctx.attemptTimeoutMs);
    } catch (error) {
      failure = error;
    }
  }
  throw failure;
}

// The request must ride the socket already dialled at the validated address, so the
// host name is never looked up again by the HTTP client.
class PinnedAgent extends Agent {
  constructor(private readonly socket: Socket) {
    super({ keepAlive: false });
  }

  override createConnection(): Socket {
    return this.socket;
  }
}

function forwardRequest(
  ctx: ProxyContext,
  request: IncomingMessage,
  response: ServerResponse,
  target: RequestTarget,
): void {
  dialValidated(ctx, target.host, target.port)
    .then((socket) => {
      const headers = stripHopByHop(request.headers);
      delete headers.host;
      const forwarded = ctx.track(
        httpRequest({
          agent: new PinnedAgent(socket),
          method: request.method,
          path: target.path,
          headers: { ...headers, host: `${target.host}:${target.port}` },
        }),
      );
      forwarded.on('response', (upstream: IncomingMessage) => {
        response.writeHead(upstream.statusCode ?? 502, stripHopByHop(upstream.headers));
        upstream.pipe(response);
      });
      forwarded.on('error', () => {
        if (!response.headersSent) {
          writeStatus(response, 502);
        }
        response.end();
      });
      request.pipe(forwarded);
      request.on('error', () => forwarded.destroy());
    })
    .catch((error: unknown) => {
      if (error instanceof PolicyRefusal) {
        ctx.onRefusal();
        writeStatus(response, 403);
        return;
      }
      writeStatus(response, 502);
    });
}

function handleHttpRequest(
  ctx: ProxyContext,
  request: IncomingMessage,
  response: ServerResponse,
): void {
  const target = requestTarget(request);
  if (target === undefined) {
    ctx.onRefusal();
    writeStatus(response, 403);
    return;
  }
  forwardRequest(ctx, request, response, target);
}

/** Tunnels raw bytes over a connected validated socket; upstream bytes go first. */
function relayTunnel(
  client: Duplex,
  upstream: Socket,
  upstreamData: Buffer,
  clientPreamble: string | undefined,
): void {
  if (client.destroyed) {
    upstream.destroy();
    return;
  }
  if (clientPreamble !== undefined) {
    client.write(clientPreamble);
  }
  if (upstreamData.length > 0) {
    upstream.write(upstreamData);
  }
  upstream.pipe(client);
  client.pipe(upstream);
  upstream.on('error', () => client.destroy());
  client.on('error', () => upstream.destroy());
  client.on('close', () => upstream.destroy());
}

function refuseTunnel(ctx: ProxyContext, client: Duplex, error: unknown): void {
  if (error instanceof PolicyRefusal) {
    deny(ctx, client);
    return;
  }
  client.destroy();
}

function handleConnect(
  ctx: ProxyContext,
  request: IncomingMessage,
  client: Duplex,
  head: Buffer,
): void {
  ctx.track(client);
  const target = splitAuthority(request.url ?? '');
  if (target === undefined) {
    deny(ctx, client);
    return;
  }
  dialValidated(ctx, target.host, target.port)
    .then((upstream) => {
      relayTunnel(client, upstream, head, establishedResponse);
    })
    .catch((error: unknown) => refuseTunnel(ctx, client, error));
}

/** Rebuilds an absolute-form upgrade request as origin form for the validated server. */
function originFormHead(request: IncomingMessage, path: string): string {
  const lines = [`${request.method ?? 'GET'} ${path} HTTP/1.1`];
  for (let index = 0; index < request.rawHeaders.length; index += 2) {
    const name = request.rawHeaders[index] ?? '';
    const value = request.rawHeaders[index + 1] ?? '';
    if (name.toLowerCase() !== 'proxy-connection') {
      lines.push(`${name}: ${value}`);
    }
  }
  return `${lines.join('\r\n')}\r\n\r\n`;
}

// Plain ws:// WebSockets arrive as proxy requests with an Upgrade header.
function handleUpgrade(
  ctx: ProxyContext,
  request: IncomingMessage,
  client: Duplex,
  head: Buffer,
): void {
  ctx.track(client);
  const target = requestTarget(request);
  if (target === undefined) {
    deny(ctx, client);
    return;
  }
  dialValidated(ctx, target.host, target.port)
    .then((upstream) => {
      const prefix = Buffer.from(originFormHead(request, target.path), 'latin1');
      relayTunnel(client, upstream, Buffer.concat([prefix, head]), undefined);
    })
    .catch((error: unknown) => refuseTunnel(ctx, client, error));
}

function listenLoopback(
  server: Server,
  sockets: ReadonlySet<{ destroy(): void }>,
): Promise<GuardProxy> {
  // Executor form: `Promise.withResolvers` is ES2024 and this workspace targets ES2022.
  return new Promise<GuardProxy>((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      if (address === null || typeof address === 'string') {
        reject(new Error('guard proxy did not bind a TCP port'));
        return;
      }
      resolve({
        server: `http://127.0.0.1:${address.port}`,
        close: () =>
          new Promise<void>((done) => {
            for (const socket of sockets) {
              socket.destroy();
            }
            server.close(() => done());
          }),
      });
    });
  });
}

/**
 * Starts the guard proxy on 127.0.0.1. `onRefusal` fires for every refused connection
 * attempt; TCP-level connect failures after validation are not refusals.
 */
export function startGuardProxy(
  policy: OriginPolicy,
  onRefusal: () => void,
  options: GuardProxyOptions = {},
): Promise<GuardProxy> {
  // Both TCP sockets and outbound ClientRequests are tracked so `close()` tears down
  // every tunnel, whether it is already established or still connecting.
  const sockets = new Set<{ destroy(): void }>();
  const track = <
    T extends { destroy(): void; once(event: 'close', listener: () => void): unknown },
  >(
    socket: T,
  ): T => {
    sockets.add(socket);
    socket.once('close', () => sockets.delete(socket));
    return socket;
  };
  const ctx: ProxyContext = {
    policy,
    onRefusal,
    track,
    dial: options.connect ?? connect,
    attemptTimeoutMs: options.attemptTimeoutMs ?? ATTEMPT_TIMEOUT_MS,
  };
  const server = createServer((request, response) => handleHttpRequest(ctx, request, response));
  server.on('connect', (request: IncomingMessage, client: Duplex, head: Buffer) => {
    handleConnect(ctx, request, client, head);
  });
  server.on('upgrade', (request: IncomingMessage, client: Duplex, head: Buffer) => {
    handleUpgrade(ctx, request, client, head);
  });
  server.on('connection', (socket: Socket) => track(socket));
  return listenLoopback(server, sockets);
}
