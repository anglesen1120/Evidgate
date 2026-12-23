// A loopback HTTP app for the browser tests of `evidgate generate`.
import { createServer, type IncomingMessage, type ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';

export type FixtureRoute = string | ((request: IncomingMessage, response: ServerResponse) => void);

export interface FixtureApp {
  /** `http://127.0.0.1:<port>`, no trailing slash. */
  readonly origin: string;
  /** Request URLs in arrival order. */
  readonly seen: string[];
  close(): Promise<void>;
}

export async function startFixtureApp(
  routes: Readonly<Record<string, FixtureRoute>>,
  host = '127.0.0.1',
): Promise<FixtureApp> {
  const seen: string[] = [];
  const server = createServer((request, response) => {
    seen.push(request.url ?? '');
    const route = routes[(request.url ?? '/').split('?')[0] ?? '/'];
    if (route === undefined) {
      response.writeHead(404).end();
    } else if (typeof route === 'string') {
      response.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }).end(route);
    } else {
      route(request, response);
    }
  });
  await new Promise<void>((resolve) => server.listen(0, host, resolve));
  return {
    origin: `http://${host}:${(server.address() as AddressInfo).port}`,
    seen,
    close: () =>
      new Promise<void>((resolve) => {
        server.closeAllConnections();
        server.close(() => resolve());
      }),
  };
}
