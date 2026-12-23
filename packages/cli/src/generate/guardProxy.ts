// Local forward proxy that Chromium is launched with. Every connection — CONNECT tunnels
// (https, wss) and absolute-form plain HTTP requests, including redirect hops the context
// route cannot see — is checked against the origin policy and dialled at the pinned IP.
import {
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

interface ProxyContext {
  readonly policy: OriginPolicy;
  readonly onRefusal: () => void;
  readonly track: <T extends Tracked>(socket: T) => T;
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

function forwardRequest(
  ctx: ProxyContext,
  request: IncomingMessage,
  response: ServerResponse,
  target: RequestTarget,
): void {
  ctx.policy
    .connectTarget(target.host, target.port)
    .then((address) => {
      const headers = stripHopByHop(request.headers);
      delete headers.host;
      const forwarded = ctx.track(
        httpRequest({
          host: address,
          port: target.port,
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

/** Tunnels raw bytes once the validated IP connects; upstream bytes go first. */
function relayTunnel(
  ctx: ProxyContext,
  client: Duplex,
  address: string,
  port: number,
  upstreamData: Buffer,
  clientPreamble: string | undefined,
): void {
  const upstream = ctx.track(connect({ host: address, port }));
  upstream.on('connect', () => {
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
  });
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
  ctx.policy
    .connectTarget(target.host, target.port)
    .then((address) => {
      relayTunnel(ctx, client, address, target.port, head, establishedResponse);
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
  ctx.policy
    .connectTarget(target.host, target.port)
    .then((address) => {
      const prefix = Buffer.from(originFormHead(request, target.path), 'latin1');
      relayTunnel(ctx, client, address, target.port, Buffer.concat([prefix, head]), undefined);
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
export function startGuardProxy(policy: OriginPolicy, onRefusal: () => void): Promise<GuardProxy> {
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
  const ctx: ProxyContext = { policy, onRefusal, track };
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
