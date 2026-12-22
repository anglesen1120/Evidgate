// The report column labels are keyed by the report's language, so they cannot live in the
// Angular message catalogue. This Node-only spec reads the C# source and the TS mirror from
// disk and fails when any key, set, English or Vietnamese text drifts.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, test } from '@playwright/test';

type Label = readonly [english: string, vietnamese: string];

interface Catalogue {
  readonly headers: Map<string, Label>;
  readonly values: Map<string, Map<string, Label>>;
}

const WEB_ROOT = resolve(__dirname, '../..');
const CSHARP_FILE = resolve(
  WEB_ROOT,
  '../../src/Modules/Evidgate.Modules.Authoring/Application/Reports/Rendering/ReportColumnLabels.cs',
);
const TS_FILE = resolve(WEB_ROOT, 'src/app/features/authoring/reports/report-column-labels.ts');

const MIN_HEADERS = 17;
const MIN_SETS = 5;
const MIN_SET_ENTRIES = 2;
const MIN_VALUE_ENTRIES = 19;

function blockBetween(source: string, start: string, end: string): string {
  const from = source.indexOf(start);
  if (from < 0) {
    throw new Error(`missing marker: ${start}`);
  }
  const to = source.indexOf(end, from + start.length);
  if (to < 0) {
    throw new Error(`missing marker: ${end}`);
  }
  return source.slice(from + start.length, to);
}

function addLabel(
  target: Map<string, Label>,
  key: string,
  english: string,
  vietnamese: string,
  source: string,
): void {
  if (target.has(key)) {
    throw new Error(`duplicate label ${key} in ${source}`);
  }
  target.set(key, [english, vietnamese]);
}

function unescapeCSharp(value: string): string {
  return value.replace(/\\(["\\])/g, '$1');
}

function unescapeTypeScript(value: string): string {
  return value.replace(/\\(['\\])/g, '$1');
}

function parseCSharp(source: string): Catalogue {
  const setNames = new Map<string, string>();
  for (const match of source.matchAll(/internal const string (\w+) = "([^"]+)";/g)) {
    setNames.set(match[1] ?? '', match[2] ?? '');
  }

  const tableBlock = blockBetween(
    source,
    'Dictionary<string, (string English, string Vietnamese)> Table = new()',
    '\n    };',
  );
  const headers = new Map<string, Label>();
  const csharpRow = /\["([^"]+)"\]\s*=\s*\(\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"\s*\)/g;
  for (const match of tableBlock.matchAll(csharpRow)) {
    addLabel(
      headers,
      match[1] ?? '',
      unescapeCSharp(match[2] ?? ''),
      unescapeCSharp(match[3] ?? ''),
      'ReportColumnLabels.cs',
    );
  }

  const valuesBlock = blockBetween(
    source,
    'Values = new()',
    'private static readonly Dictionary<string, (string English, string Vietnamese)> Table',
  );
  const values = new Map<string, Map<string, Label>>();
  const csharpSet = /\[(\w+)\]\s*=\s*new\(\)\s*\{([\s\S]*?)\n\s*\},/g;
  for (const setMatch of valuesBlock.matchAll(csharpSet)) {
    const setName = setNames.get(setMatch[1] ?? '');
    if (setName === undefined) {
      throw new Error(`unknown set constant ${setMatch[1] ?? ''}`);
    }
    const entries = new Map<string, Label>();
    for (const row of (setMatch[2] ?? '').matchAll(csharpRow)) {
      addLabel(
        entries,
        row[1] ?? '',
        unescapeCSharp(row[2] ?? ''),
        unescapeCSharp(row[3] ?? ''),
        `ReportColumnLabels.cs ${setName}`,
      );
    }
    if (values.has(setName)) {
      throw new Error(`duplicate value set ${setName}`);
    }
    values.set(setName, entries);
  }

  return { headers, values };
}

function parseTypeScript(source: string): Catalogue {
  const withoutComments = source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
  if (withoutComments.includes('$localize')) {
    throw new Error('report-column-labels.ts must not use $localize');
  }

  const headersBlock = blockBetween(source, 'const HEADERS = {', '} as const');
  const headers = new Map<string, Label>();
  const tsRow = /^\s*(\w+):\s*\[\s*'((?:[^'\\]|\\.)*)'\s*,\s*'((?:[^'\\]|\\.)*)'\s*\],?\s*$/gm;
  for (const match of headersBlock.matchAll(tsRow)) {
    addLabel(
      headers,
      match[1] ?? '',
      unescapeTypeScript(match[2] ?? ''),
      unescapeTypeScript(match[3] ?? ''),
      'report-column-labels.ts HEADERS',
    );
  }

  const valuesBlock = blockBetween(source, 'const VALUES', '\n};');
  const values = new Map<string, Map<string, Label>>();
  const tsSet = /^ {2}(\w+):\s*\{\n([\s\S]*?)\n {2}\},/gm;
  for (const setMatch of valuesBlock.matchAll(tsSet)) {
    const setName = setMatch[1] ?? '';
    const entries = new Map<string, Label>();
    for (const row of (setMatch[2] ?? '').matchAll(tsRow)) {
      addLabel(
        entries,
        row[1] ?? '',
        unescapeTypeScript(row[2] ?? ''),
        unescapeTypeScript(row[3] ?? ''),
        `report-column-labels.ts ${setName}`,
      );
    }
    values.set(setName, entries);
  }

  const typeMatch = /type ReportValueSet = ([^;]+);/.exec(source);
  if (!typeMatch) {
    throw new Error('missing ReportValueSet union');
  }
  const declaredSets = [...(typeMatch[1] ?? '').matchAll(/'(\w+)'/g)].map(
    (match) => match[1] ?? '',
  );
  const declared = declaredSets.sort().join(',');
  const defined = [...values.keys()].sort().join(',');
  if (declared !== defined) {
    throw new Error(`ReportValueSet (${declared}) does not match VALUES (${defined})`);
  }

  return { headers, values };
}

test('report-column-labels.ts mirrors ReportColumnLabels.cs', () => {
  const csharp = parseCSharp(readFileSync(CSHARP_FILE, 'utf8'));
  const ts = parseTypeScript(readFileSync(TS_FILE, 'utf8'));

  expect(csharp.headers.size, 'C# header table size').toBeGreaterThanOrEqual(MIN_HEADERS);
  expect(csharp.values.size, 'C# value set count').toBeGreaterThanOrEqual(MIN_SETS);
  expect(ts.headers.size, 'TS header table size').toBeGreaterThanOrEqual(MIN_HEADERS);
  expect(ts.values.size, 'TS value set count').toBeGreaterThanOrEqual(MIN_SETS);

  let csharpEntries = 0;
  for (const [setName, entries] of csharp.values) {
    expect(entries.size, `C# set ${setName} size`).toBeGreaterThanOrEqual(MIN_SET_ENTRIES);
    csharpEntries += entries.size;
  }
  let tsEntries = 0;
  for (const [setName, entries] of ts.values) {
    expect(entries.size, `TS set ${setName} size`).toBeGreaterThanOrEqual(MIN_SET_ENTRIES);
    tsEntries += entries.size;
  }
  expect(csharpEntries, 'C# value entries').toBeGreaterThanOrEqual(MIN_VALUE_ENTRIES);
  expect(tsEntries, 'TS value entries').toBeGreaterThanOrEqual(MIN_VALUE_ENTRIES);

  expect(Object.fromEntries(ts.headers), 'header keys and en/vi text').toEqual(
    Object.fromEntries(csharp.headers),
  );
  expect([...ts.values.keys()].sort(), 'value set names').toEqual([...csharp.values.keys()].sort());
  for (const [setName, entries] of csharp.values) {
    expect(Object.fromEntries(ts.values.get(setName) ?? []), `set ${setName}`).toEqual(
      Object.fromEntries(entries),
    );
  }
});
