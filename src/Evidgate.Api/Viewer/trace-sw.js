// The Service Worker the viewer's pages register. It runs the packaged worker, kept byte for byte beside it, and
// narrows what that worker answers: a document drawn from an uploaded trace gets a second policy, and no such
// document keeps the content token in its address, where a navigation would send it as the Referer.
/* global self, importScripts, crypto */
'use strict';

// Sent beside the packaged nonce policy, so a browser enforces both. A snapshot's images, style sheets and fonts
// keep their recorded http(s) addresses and are answered from the trace. Not every browser asks the worker for a
// media file, so only inline media is drawn. None of this stops a navigation.
const SNAPSHOT_POLICY = [
  "default-src 'none'",
  "script-src 'unsafe-inline'",
  "style-src 'unsafe-inline' data: http: https:",
  'img-src data: blob: http: https:',
  'font-src data: http: https:',
  "frame-src 'self' data:",
  'media-src data:',
  'base-uri http: https:',
  "form-action 'none'",
].join('; ');

const OWN_PAGES = ['index.html', 'snapshot.html'];
/** The reads of the packaged worker that name a trace and are answered by it, never by the network. */
const TRACE_READS = /^(contexts$|snapshotInfo\/|closest-screenshot\/|file\/)/;

const scope = new URL(self.registration.scope);
// Held in memory alone: a restarted worker learns them again from the next read of a viewer page.
const aliases = new Map();
const originals = new Map();

const fetchPackaged = self.fetch.bind(self);
self.fetch = (input, init) =>
  fetchPackaged(originals.get(input?.url ?? String(input)) ?? input, init);

/** A trace address that carries a token becomes the same address with a random key for its query. */
function conceal(address) {
  const url = new URL(address, self.location.href);
  if (!url.searchParams.has('t')) {
    return address;
  }
  let alias = aliases.get(url.href);
  if (!alias) {
    const original = url.href;
    url.search = `?k=${crypto.randomUUID()}`;
    alias = url.href;
    aliases.set(original, alias);
    originals.set(alias, original);
  }
  return alias;
}

/** The second policy, on every document the worker answers that is not a page of the viewer itself. */
function restrict(response, path) {
  if (
    OWN_PAGES.includes(path) ||
    !/^\s*text\/html/i.test(response.headers.get('content-type') ?? '')
  ) {
    return response;
  }
  const headers = new Headers(response.headers);
  headers.append('Content-Security-Policy', SNAPSHOT_POLICY);
  return new Response(response.body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}

function answer(event, packaged) {
  const request = event.request;
  const url = new URL(request.url);
  const path =
    url.origin === scope.origin && url.pathname.startsWith(scope.pathname)
      ? url.pathname.slice(scope.pathname.length)
      : undefined;
  let seen = request;

  const trace = url.searchParams.get('trace');
  if (path !== undefined && !OWN_PAGES.includes(path) && trace) {
    const alias = conceal(trace);
    if (alias !== trace) {
      url.searchParams.set('trace', alias);
      // A document keeps the address it was asked by, so it is sent to ask again by the alias.
      if (request.mode === 'navigate') {
        event.respondWith(Response.redirect(url.href));
        return;
      }
      if (TRACE_READS.test(path)) {
        const { method, destination, headers } = request;
        seen = { url: url.href, method, destination, headers };
      }
    }
  }

  packaged({
    request: seen,
    clientId: event.clientId,
    resultingClientId: event.resultingClientId,
    respondWith: (answered) =>
      event.respondWith(Promise.resolve(answered).then((response) => restrict(response, path))),
  });
}

self.addEventListener = (type, listener, options) =>
  EventTarget.prototype.addEventListener.call(
    self,
    type,
    type === 'fetch' ? (event) => answer(event, listener) : listener,
    options,
  );
importScripts('sw.pinned.js');
delete self.addEventListener;
