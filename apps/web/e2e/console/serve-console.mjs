#!/usr/bin/env node
// Serves the built operator console the way the API does (`OperatorConsoleEndpoints.cs`): one base
// path, the CSP template with a fresh nonce on every answer, a redirect to the default locale, and
// the locale's document for a deep link. The operator API itself is mocked in the browser.
import { randomBytes } from 'node:crypto';
import { createReadStream, readFileSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const BASE = '/internal/operator/console';
const LOCALES = ['en', 'vi'];
const DEFAULT_LOCALE = 'vi';
const SAFE_SEGMENT = /^(?!\.+$)[A-Za-z0-9._-]+$/;
const TYPES = {
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.txt': 'text/plain; charset=utf-8',
  '.woff2': 'font/woff2',
};

const root = resolve(
  fileURLToPath(new URL('../../projects/console/dist/browser', import.meta.url)),
);
// Read at start, so a missing build fails the run instead of serving 404s.
const csp = readFileSync(join(root, 'csp-template.txt'), 'utf8').trim();
const documents = new Map(
  LOCALES.map((locale) => [locale, readFileSync(join(root, locale, 'index.html'), 'utf8')]),
);

/** The path's segments below the base, or `null` when one of them is not a plain name. */
function segmentsOf(rest) {
  if (rest === '') return [];
  if (!rest.startsWith('/')) return null;
  const parts = rest.slice(1).split('/');
  const last = parts.length - 1;
  const bad = parts.some((part, i) => (part === '' ? i !== last : !SAFE_SEGMENT.test(part)));
  if (bad) return null;
  return parts[last] === '' ? parts.slice(0, last) : parts;
}

function isFile(path) {
  return statSync(path, { throwIfNoEntry: false })?.isFile() ?? false;
}

function answer(request, response) {
  const nonce = randomBytes(16).toString('base64');
  response.setHeader('X-Content-Type-Options', 'nosniff');
  response.setHeader('Referrer-Policy', 'no-referrer');
  response.setHeader('Content-Security-Policy', csp.replaceAll('{nonce}', nonce));
  const end = (status, headers = {}, body = undefined) => {
    response.writeHead(status, headers);
    response.end(request.method === 'HEAD' ? undefined : body);
  };

  const [path, query] = request.url.split('?', 2);
  const rest = path.startsWith(BASE) ? path.slice(BASE.length) : null;
  const segments = rest === null ? null : segmentsOf(rest);
  if (segments === null) return end(404);
  const search = query === undefined ? '' : `?${query}`;
  const [locale, ...file] = segments;
  if (!LOCALES.includes(locale)) {
    return end(302, { Location: `${BASE}/${DEFAULT_LOCALE}${rest === '' ? '/' : rest}${search}` });
  }
  const directory = rest.endsWith('/');
  if (file.length === 0 && !directory) {
    return end(302, { Location: `${BASE}/${locale}/${search}` });
  }

  const asked = file.length === 1 && file[0] === 'index.html';
  const physical = join(root, locale, ...file);
  if (file.length > 0 && !asked && isFile(physical)) {
    const name = file.at(-1);
    const hashed = /-[A-Z0-9]{8}\.[a-z0-9]+$/.test(name);
    response.writeHead(200, {
      'Content-Type': TYPES[extname(name)] ?? 'application/octet-stream',
      'Cache-Control': hashed ? 'private, max-age=31536000, immutable' : 'no-store',
    });
    if (request.method === 'HEAD') return response.end();
    return createReadStream(physical).pipe(response);
  }
  if (!asked && !directory && file.length > 0 && extname(file.at(-1)) !== '') return end(404);
  return end(
    200,
    { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' },
    documents.get(locale).replaceAll('__CSP_NONCE__', nonce),
  );
}

createServer(answer).listen(Number(process.env['EVIDGATE_CONSOLE_E2E_PORT']), '127.0.0.1');
