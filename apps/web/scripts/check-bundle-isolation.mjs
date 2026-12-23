#!/usr/bin/env node
// The customer application and the operator console are served on two origins: neither bundle may
// carry the other's source, routes or wording. Read from the production outputs, two ways: what the
// builder says went in, and what the files actually hold. It fails closed: a missing output, or a
// marker set that finds nothing even in the bundle it comes from, is a failure and never a pass.
//
// CLI: node scripts/check-bundle-isolation.mjs [--root <apps/web directory>]
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { extname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const SCANNED = new Set(['.js', '.css', '.html', '.json', '.txt']);
/** Shorter pieces are ordinary words that both applications use. */
const MIN_MARKER = 16;
/** Catalogue id areas both applications may compile in. */
const SHARED_AREAS = new Set(['shared', 'shell', 'core', 'ui', 'console']);

/** Text that only one side may hold, whatever file it was typed into. */
const WEB_FORBIDDEN = [/\/internal\/operator/, /evidgate_operator/, /\["ops-[a-z-]+"/];
const CONSOLE_FORBIDDEN = [/\/v1\//, /:orgId\b/, /:projectId\b/];

/** Application source the console may compile in; anything else under `src/` is the customer's. */
const CONSOLE_MAY_USE = [
  'projects/console/',
  'src/app/shared/',
  'src/app/ui/',
  'src/app/core/http/',
  'src/styles',
];

function filesUnder(directory) {
  return readdirSync(directory, { withFileTypes: true, recursive: true })
    .filter((entry) => entry.isFile() && SCANNED.has(extname(entry.name)))
    .map((entry) => join(entry.parentPath, entry.name));
}

/** `{ locale: [{ file, text }] }` of one application's `dist/browser`. */
function readBundle(browser) {
  if (!existsSync(browser)) throw new Error(`no ${browser}: build both applications first`);
  const locales = readdirSync(browser, { withFileTypes: true }).filter((e) => e.isDirectory());
  if (locales.length === 0) throw new Error(`${browser} holds no locale directory`);
  return Object.fromEntries(
    locales.map(({ name }) => [
      name,
      filesUnder(join(browser, name)).map((file) => ({ file, text: readFileSync(file, 'utf8') })),
    ]),
  );
}

/** Source files that contributed bytes, per the builder's metafile. */
function bundledInputs(statsFile) {
  if (!existsSync(statsFile)) throw new Error(`no ${statsFile}: build with statsJson on`);
  const { outputs } = JSON.parse(readFileSync(statsFile, 'utf8'));
  const inputs = new Set();
  for (const output of Object.values(outputs)) {
    for (const [input, size] of Object.entries(output.inputs ?? {})) {
      if (size.bytesInOutput > 0) inputs.add(input.replace(/^angular:[a-z-]+:/, ''));
    }
  }
  if (inputs.size === 0) throw new Error(`${statsFile} lists no input`);
  return [...inputs];
}

const ENTITIES = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" };

/** `[{ area, pieces }]` of an XLIFF catalogue: the literal runs of each source and target. */
function readCatalogue(file) {
  const xml = readFileSync(file, 'utf8');
  return [...xml.matchAll(/<trans-unit id="([^"]+)"[\s\S]*?<\/trans-unit>/g)].map((unit) => ({
    area: unit[1].split('.')[0],
    pieces: [...unit[0].matchAll(/<(source|target)\b[^>]*>([\s\S]*?)<\/\1>/g)].flatMap((segment) =>
      segment[2]
        .split(/<[^>]*>/)
        .map((piece) => piece.replace(/&(amp|lt|gt|quot|apos);/g, (_m, name) => ENTITIES[name]))
        .map((piece) => piece.trim())
        .filter((piece) => piece.length >= MIN_MARKER),
    ),
  }));
}

/** The pieces of `own` that appear nowhere in the other wording both applications may use. */
function markers(own, allowed) {
  const shared = allowed.flatMap((unit) => unit.pieces).join('\n');
  return [...new Set(own.flatMap((unit) => unit.pieces))].filter((p) => !shared.includes(p));
}

function findText(bundle, needles) {
  const found = [];
  for (const files of Object.values(bundle)) {
    for (const { file, text } of files) {
      for (const needle of needles) {
        const hit = typeof needle === 'string' ? text.includes(needle) : needle.test(text);
        if (hit) found.push(`${file}: ${String(needle)}`);
      }
    }
  }
  return found;
}

/** A marker set proves nothing unless each locale of its own bundle holds some of it. */
function requireMarkersAt(bundle, needles, name) {
  for (const [locale, files] of Object.entries(bundle)) {
    const present = needles.some((needle) => files.some(({ text }) => text.includes(needle)));
    if (!present) {
      throw new Error(`no ${name} wording found in the ${name} ${locale} bundle: check is blind`);
    }
  }
}

/** No inline script, no absolute address, and the policy template the host serves is strict. */
function consoleDocumentProblems(browser, bundle) {
  const problems = [];
  for (const files of Object.values(bundle)) {
    for (const { file, text } of files.filter((f) => f.file.endsWith('index.html'))) {
      if (/<script(?![^>]*\bsrc=)[^>]*>/i.test(text)) problems.push(`${file}: inline script`);
      if (/\b(?:src|href)="(?:[a-z]+:)?\/\//i.test(text)) problems.push(`${file}: foreign address`);
    }
  }
  const template = join(browser, 'csp-template.txt');
  const policy = existsSync(template) ? readFileSync(template, 'utf8') : '';
  for (const required of ['{nonce}', "frame-ancestors 'none'", "script-src 'self';"]) {
    if (!policy.includes(required)) problems.push(`${template}: missing ${required}`);
  }
  return problems;
}

/** Every violation, or an empty list. Throws when the check cannot see what it has to judge. */
export function checkIsolation(root) {
  const webBrowser = join(root, 'dist/browser');
  const consoleBrowser = join(root, 'projects/console/dist/browser');
  const web = readBundle(webBrowser);
  const operator = readBundle(consoleBrowser);

  const webWords = readCatalogue(join(root, 'src/locale/messages.vi.xlf'));
  const consoleWords = readCatalogue(join(root, 'projects/console/src/locale/messages.vi.xlf'));
  const consoleOnly = markers(consoleWords, webWords);
  const customerOnly = markers(
    webWords.filter((unit) => !SHARED_AREAS.has(unit.area)),
    [...consoleWords, ...webWords.filter((unit) => SHARED_AREAS.has(unit.area))],
  );
  requireMarkersAt(operator, consoleOnly, 'console');
  requireMarkersAt(web, customerOnly, 'customer');

  const webInputs = bundledInputs(join(root, 'dist/browser-stats.json'));
  const consoleInputs = bundledInputs(join(root, 'projects/console/dist/browser-stats.json'));
  return [
    ...findText(web, [...WEB_FORBIDDEN, ...consoleOnly]),
    ...findText(operator, [...CONSOLE_FORBIDDEN, ...customerOnly]),
    ...consoleDocumentProblems(consoleBrowser, operator),
    ...webInputs
      .filter((input) => input.includes('projects/console/'))
      .map((input) => `customer bundle compiles in ${input}`),
    ...consoleInputs
      .filter((input) => input.startsWith('src/') || input.startsWith('projects/'))
      .filter((input) => !CONSOLE_MAY_USE.some((prefix) => input.startsWith(prefix)))
      .map((input) => `console bundle compiles in ${input}`),
    ...consoleInputs
      .filter((input) => input.includes('sdk.gen'))
      .map((input) => `console bundle compiles in the customer API operations: ${input}`),
  ];
}

const invoked = process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (invoked) {
  const flag = process.argv.indexOf('--root');
  const root =
    flag === -1
      ? resolve(fileURLToPath(new URL('..', import.meta.url)))
      : resolve(process.argv[flag + 1] ?? '');
  try {
    const problems = checkIsolation(root);
    if (problems.length > 0) {
      console.error(`bundle isolation failed:\n  ${problems.slice(0, 40).join('\n  ')}`);
      process.exitCode = 1;
    } else {
      console.log('bundle isolation: customer and operator console bundles are separate');
    }
  } catch (error) {
    console.error(`bundle isolation could not run: ${error.message}`);
    process.exitCode = 1;
  }
}
