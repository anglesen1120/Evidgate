// `evidgate-scripts.json`, the committed list of approved script hashes: closed shape, no time
// stamp and a fixed order, so pulling the same revisions twice writes the same bytes.
import { join } from 'node:path';

import { readFileBounded } from '../boundedFile.js';
import { isRecord } from '../commands/catalogPushDiscovery.js';
import { CliError } from '../errors.js';

export const scriptListName = 'evidgate-scripts.json';
/** A run create takes at most this many pins, so a list never holds more. */
export const maxListedScripts = 200;
const listVersion = 1;
const maxListBytes = 64 * 1024;
/** Four times the server's 256 KiB content cap, so a copy that gained CR bytes is still named. */
export const maxScriptBytes = 1024 * 1024;
export const scriptIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
export const scriptHashPattern = /^sha256:[0-9a-f]{64}$/;

export interface ListedScript {
  readonly scriptId: string;
  readonly contentHash: string;
}

/** The only file name a script is stored under; `scriptId` must already be a validated id. */
export const scriptFileName = (scriptId: string): string => `${scriptId}.spec.ts`;

export function serializeScriptList(scripts: readonly ListedScript[]): string {
  const sorted = [...scripts].sort((left, right) => (left.scriptId < right.scriptId ? -1 : 1));
  const document = {
    version: listVersion,
    scripts: sorted.map((script) => ({
      script_id: script.scriptId,
      file: scriptFileName(script.scriptId),
      content_hash: script.contentHash,
    })),
  };
  return `${JSON.stringify(document, null, 2)}\n`;
}

/** No value of a refused list is echoed: it may hold a path. */
function invalidList(reason: string): CliError {
  return new CliError(`${scriptListName} ${reason}`, {
    code: 'script_list_invalid',
    hint: 'restore the committed list, or remove it and run evidgate scripts pull again',
  });
}

function hasExactly(value: unknown, members: readonly string[]): value is Record<string, unknown> {
  if (!isRecord(value) || Array.isArray(value)) return false;
  const found = Object.keys(value);
  return found.length === members.length && members.every((member) => found.includes(member));
}

function parseEntry(entry: unknown): ListedScript {
  if (!hasExactly(entry, ['script_id', 'file', 'content_hash'])) {
    throw invalidList('has an entry that is not exactly script_id, file and content_hash');
  }
  const { script_id: scriptId, file, content_hash: contentHash } = entry;
  if (typeof scriptId !== 'string' || !scriptIdPattern.test(scriptId)) {
    throw invalidList('has a script_id that is not a lower-case UUID');
  }
  if (file !== scriptFileName(scriptId)) {
    throw invalidList('has a file name other than <script_id>.spec.ts');
  }
  if (typeof contentHash !== 'string' || !scriptHashPattern.test(contentHash)) {
    throw invalidList('has a content_hash that is not sha256:<64 hex>');
  }
  return { scriptId, contentHash };
}

export function parseScriptList(text: string): readonly ListedScript[] {
  let parsed: unknown;
  try {
    parsed = JSON.parse(text) as unknown;
  } catch {
    throw invalidList('is not JSON');
  }
  if (
    !hasExactly(parsed, ['version', 'scripts']) ||
    parsed.version !== listVersion ||
    !Array.isArray(parsed.scripts)
  ) {
    throw invalidList(`is not a version ${listVersion} script list`);
  }
  if (parsed.scripts.length > maxListedScripts) {
    throw invalidList(`lists more than ${maxListedScripts} scripts`);
  }
  const scripts = parsed.scripts.map(parseEntry);
  if (new Set(scripts.map((script) => script.scriptId)).size !== scripts.length) {
    throw invalidList('lists a script twice');
  }
  return scripts;
}

export interface ScriptList {
  readonly text: string;
  readonly scripts: readonly ListedScript[];
}

/** The list of `directory`, or `undefined` when there is no list file there. */
export async function readScriptList(directory: string): Promise<ScriptList | undefined> {
  const read = await readFileBounded(join(directory, scriptListName), maxListBytes);
  if (!read.ok) {
    if (read.failure.kind === 'unreadable' && read.failure.errno === 'ENOENT') return undefined;
    throw invalidList('cannot be read as a regular file of at most 64 KiB');
  }
  const text = Buffer.from(read.bytes).toString('utf8');
  return { text, scripts: parseScriptList(text) };
}
