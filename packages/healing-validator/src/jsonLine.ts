// Reads the one JSON line of a request from untrusted bytes. Everything the later shape check
// would otherwise have to guard against is refused here, before any value reaches it.
import type { Readable } from 'node:stream';

import { loneSurrogate } from './parse.js';

/** The longest line a request may be, terminator excluded. */
export const MAX_REQUEST_BYTES = 1_048_576;
/** A request nests four levels; this bounds the recursion of everything that walks it. */
export const MAX_JSON_DEPTH = 16;
// One `\n` or `\r\n` may follow the line.
const TERMINATOR_BYTES = 2;

export type LineRefusal = 'input_invalid' | 'patch_too_large';

export type LineResult =
  | { readonly ok: true; readonly value: unknown }
  | { readonly ok: false; readonly code: LineRefusal };

export type InputRead =
  | { readonly kind: 'bytes'; readonly bytes: Uint8Array }
  | { readonly kind: 'too_large' }
  | { readonly kind: 'timeout' };

/** Collects the stream, and stops reading as soon as it is past the limit or the deadline. */
export function readBoundedInput(stream: Readable, deadlineMs: number): Promise<InputRead> {
  // The executor form: the workspace targets ES2022, which has no `Promise.withResolvers`.
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = [];
    let total = 0;
    const timer = setTimeout(() => finish({ kind: 'timeout' }), deadlineMs);
    function finish(answer: InputRead): void {
      clearTimeout(timer);
      stream.off('data', onData);
      stream.off('end', onEnd);
      stream.off('error', onError);
      stream.destroy();
      resolve(answer);
    }
    function onData(chunk: Buffer | string): void {
      const buffer = typeof chunk === 'string' ? Buffer.from(chunk, 'utf8') : chunk;
      total += buffer.length;
      if (total > MAX_REQUEST_BYTES + TERMINATOR_BYTES) {
        finish({ kind: 'too_large' });
        return;
      }
      chunks.push(buffer);
    }
    function onEnd(): void {
      finish({ kind: 'bytes', bytes: Buffer.concat(chunks, total) });
    }
    function onError(error: Error): void {
      clearTimeout(timer);
      reject(error);
    }
    stream.on('data', onData);
    stream.once('end', onEnd);
    stream.once('error', onError);
  });
}

const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });

/** End of the line: one trailing `\n` or `\r\n` is not part of it. */
function lineEnd(bytes: Uint8Array): number {
  let end = bytes.length;
  if (end > 0 && bytes[end - 1] === 0x0a) {
    end -= 1;
    if (end > 0 && bytes[end - 1] === 0x0d) end -= 1;
  }
  return end;
}

/** Index after the string that opens at `start`, or -1 when it never closes. */
function stringEnd(text: string, start: number): number {
  for (let index = start + 1; index < text.length; index += 1) {
    const unit = text.charCodeAt(index);
    if (unit === 0x5c) index += 1;
    else if (unit === 0x22) return index + 1;
  }
  return -1;
}

interface Frame {
  /** Keys seen so far; null for an array. */
  readonly keys: Set<string> | null;
  expectKey: boolean;
}

/**
 * Whether the text stays inside the depth limit and no object repeats a key, compared after
 * unescaping. For text `JSON.parse` refuses the answer does not matter, so a structure that is
 * not JSON may be judged either way.
 */
function structureAllowed(text: string): boolean {
  const stack: Frame[] = [];
  let index = 0;
  while (index < text.length) {
    const unit = text.charCodeAt(index);
    const top = stack.at(-1);
    if (unit === 0x22) {
      const end = stringEnd(text, index);
      if (end < 0) return false;
      if (top?.keys !== undefined && top.keys !== null && top.expectKey) {
        let key: unknown;
        try {
          key = JSON.parse(text.slice(index, end));
        } catch {
          return false;
        }
        if (typeof key !== 'string' || key === '__proto__' || loneSurrogate.test(key)) return false;
        if (top.keys.has(key)) return false;
        top.keys.add(key);
        top.expectKey = false;
      }
      index = end;
      continue;
    }
    if (unit === 0x7b || unit === 0x5b) {
      if (stack.length >= MAX_JSON_DEPTH) return false;
      stack.push({ keys: unit === 0x7b ? new Set() : null, expectKey: unit === 0x7b });
    } else if (unit === 0x7d || unit === 0x5d) {
      stack.pop();
    } else if (unit === 0x2c && top?.keys) {
      top.expectKey = true;
    }
    index += 1;
  }
  return true;
}

/** A parsed string with a lone surrogate would later be written as U+FFFD. */
function wellFormed(value: unknown): boolean {
  if (typeof value === 'string') return !loneSurrogate.test(value);
  if (Array.isArray(value)) return value.every(wellFormed);
  if (value !== null && typeof value === 'object') return Object.values(value).every(wellFormed);
  return true;
}

/** Strict JSON of exactly one line; the answer never carries any of the input. */
export function parseJsonLine(bytes: Uint8Array): LineResult {
  const end = lineEnd(bytes);
  if (end > MAX_REQUEST_BYTES) return { ok: false, code: 'patch_too_large' };
  const invalid = { ok: false, code: 'input_invalid' } as const;
  let text: string;
  try {
    text = decoder.decode(bytes.subarray(0, end));
  } catch {
    return invalid;
  }
  // A second line, or none: JSON whitespace would allow a raw line break between tokens.
  if (text.length === 0 || text.includes('\n') || text.includes('\r')) return invalid;
  if (!structureAllowed(text)) return invalid;
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return invalid;
  }
  return wellFormed(value) ? { ok: true, value } : invalid;
}
