// The page files of one generated script as the dialog shows them: grouped by the steps bound on
// the page, gated as the server says, and the stored outline turned into plain indented text.
// Every role and name is untrusted page text.
import type { GeneratedScriptArtifact } from '@evidgate/sdk';

import { escapeInvisibleChars } from '../../../shared/ui/values/ref-name-display';

export type ScriptFile = GeneratedScriptArtifact;

/**
 * `open` is the only answer that offers the content; anything unknown withholds it. `deleted`
 * covers a file already removed and one still waiting to be, whatever asked for its removal.
 */
export type FileAccess = 'open' | 'deleted' | 'flagged' | 'unavailable' | 'gated' | 'unchecked';

export function accessOf(file: ScriptFile): FileAccess {
  const { state, unavailable_reason: reason } = file;
  if (reason === 'deleted' || state === 'pending_delete' || state === 'deleted') return 'deleted';
  if (reason === 'flagged' || file.scan_state === 'flagged') return 'flagged';
  if (reason !== null || state !== 'ready') return 'unavailable';
  if (file.content_gated) return 'gated';
  return file.scan_state === 'clean' ? 'open' : 'unchecked';
}

/** The files taken on one page state: they name the same steps. */
export interface ScriptPageFiles {
  readonly key: string;
  readonly stepNos: readonly number[];
  readonly files: readonly ScriptFile[];
}

/** Keeps the served order, which is by first step number. */
export function pagesOf(files: readonly ScriptFile[]): readonly ScriptPageFiles[] {
  const pages = new Map<string, { key: string; stepNos: number[]; files: ScriptFile[] }>();
  for (const file of files) {
    const key = file.step_nos.join(',');
    const page = pages.get(key);
    if (page) page.files.push(file);
    else pages.set(key, { key, stepNos: file.step_nos, files: [file] });
  }
  return [...pages.values()];
}

export interface PageOutline {
  readonly text: string;
  readonly truncated: boolean;
}

/** The caps of `a11y-snapshot.v1.json`; a longer file is not an outline. */
export const OUTLINE_MAX_BYTES = 262_144;
const OUTLINE_MAX_NODES = 5000;
/** Deeper nodes stay at this indent, so a hostile depth cannot blow the text up. */
const MAX_INDENT = 32;

type Json = Readonly<Record<string, unknown>>;

function isObject(value: unknown): value is Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** One node as `- role "name" [state]`; null when it is not a node of the contract. */
function lineOf(node: unknown): string | null {
  if (!isObject(node)) return null;
  const { depth, role, name, level } = node;
  if (typeof depth !== 'number' || !Number.isInteger(depth) || depth < 0) return null;
  if (typeof role !== 'string' || (name !== undefined && typeof name !== 'string')) return null;
  let line = `${'  '.repeat(Math.min(depth, MAX_INDENT))}- ${escapeInvisibleChars(role, false)}`;
  // Quoted, so a name cannot pass for a state or start a line of its own.
  if (name !== undefined) line += ` ${escapeInvisibleChars(JSON.stringify(name), false)}`;
  if (typeof level === 'number') line += ` [level=${level}]`;
  for (const state of ['checked', 'pressed']) {
    if (node[state] === true) line += ` [${state}]`;
    else if (node[state] === 'mixed') line += ` [${state}=mixed]`;
  }
  for (const state of ['disabled', 'expanded', 'selected']) {
    if (node[state] === true) line += ` [${state}]`;
  }
  return line;
}

export function outlineOf(source: string): PageOutline | null {
  let document: unknown;
  try {
    document = JSON.parse(source);
  } catch {
    return null;
  }
  if (!isObject(document) || document['schema_version'] !== 1) return null;
  const { nodes, truncated } = document;
  if (typeof truncated !== 'boolean') return null;
  if (!Array.isArray(nodes) || nodes.length > OUTLINE_MAX_NODES) return null;
  const lines: string[] = [];
  for (const node of nodes) {
    const line = lineOf(node);
    if (line === null) return null;
    lines.push(line);
  }
  return { text: lines.join('\n'), truncated };
}
