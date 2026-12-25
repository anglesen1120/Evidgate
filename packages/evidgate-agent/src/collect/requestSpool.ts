// The attachment requests the reporter left in the spool are untrusted: the spool is writable
// from the test container. Each file is a regular file opened without following a link, read
// under the request cap, and must name this run and this shard; the rest is skipped and logged
// by code only. The number of requests one job is read for is capped, and the excess is one log.
import type { Dir, Stats } from 'node:fs';
import { lstat, opendir } from 'node:fs/promises';
import { join } from 'node:path';

import {
  errnoName,
  maxAttachmentRequestBytes,
  readAttachmentRequest,
  readFileBounded,
  type AttachmentRequest,
} from '@evidgate/cli/shared';

import type { Log } from '../log.js';
import { codeOf } from './refusal.js';

/** The most request files one job's collection reads; beyond it, every further file is ignored. */
export const maxRequestFiles = 1000;

export interface RequestEntry {
  /** The benign base name of the request file; safe to log. */
  readonly fileName: string;
  readonly request: AttachmentRequest;
}

export interface RequestSpool {
  readonly requests: readonly RequestEntry[];
}

/**
 * Reads the well-formed requests for `expected` from `directory`. A missing directory is no
 * requests; a refused directory, an unreadable file, a link or a foreign request is skipped
 * with one log entry and never throws.
 */
export async function readRequestSpool(
  directory: string,
  expected: { readonly runId: string; readonly producerId: string },
  log: Log,
): Promise<RequestSpool> {
  if (!(await isRealDirectory(directory, log))) {
    return { requests: [] };
  }
  const names: string[] = [];
  let excess = 0;
  let dir: Dir;
  try {
    dir = await opendir(directory);
  } catch (error) {
    log('attachment_requests_refused', { code: codeOf(error, 'requests_unreadable') });
    return { requests: [] };
  }
  try {
    for await (const entry of dir) {
      if (!entry.name.endsWith('.json')) continue;
      if (names.length < maxRequestFiles) {
        names.push(entry.name);
      } else {
        excess += 1;
      }
    }
  } catch (error) {
    log('attachment_requests_refused', { code: codeOf(error, 'requests_unreadable') });
    return { requests: [] };
  } finally {
    await dir.close().catch(() => undefined);
  }
  if (excess > 0) {
    log('attachment_requests_excess', { count: excess });
  }
  names.sort();
  const requests: RequestEntry[] = [];
  for (const fileName of names) {
    const request = await readEntry(join(directory, fileName), expected, fileName, log);
    if (request !== undefined) {
      requests.push({ fileName, request });
    }
  }
  return { requests };
}

async function isRealDirectory(directory: string, log: Log): Promise<boolean> {
  let info: Stats;
  try {
    info = await lstat(directory);
  } catch (error) {
    const code = errnoName(error);
    if (code === 'ENOENT' || code === 'ENOTDIR') {
      return false;
    }
    log('attachment_requests_refused', { code });
    return false;
  }
  if (info.isSymbolicLink() || !info.isDirectory()) {
    log('attachment_requests_refused', { code: 'requests_directory_refused' });
    return false;
  }
  return true;
}

async function readEntry(
  path: string,
  expected: { readonly runId: string; readonly producerId: string },
  fileName: string,
  log: Log,
): Promise<AttachmentRequest | undefined> {
  const read = await readRequestFile(path);
  if (!read.ok) {
    log('attachment_request_skipped', { code: read.code, name: fileName });
    return undefined;
  }
  const { request } = read;
  if (request.runId !== expected.runId) {
    log('attachment_request_skipped', { code: 'request_other_run', name: fileName });
    return undefined;
  }
  if (request.producerId !== expected.producerId) {
    log('attachment_request_skipped', { code: 'request_other_producer', name: fileName });
    return undefined;
  }
  return request;
}

type RequestRead =
  | { readonly ok: true; readonly request: AttachmentRequest }
  | { readonly ok: false; readonly code: string };

async function readRequestFile(path: string): Promise<RequestRead> {
  let info: Stats;
  try {
    info = await lstat(path);
  } catch (error) {
    const code = errnoName(error);
    return { ok: false, code: code === 'ENOENT' ? 'request_missing' : 'request_unreadable' };
  }
  if (info.isSymbolicLink()) {
    return { ok: false, code: 'request_link' };
  }
  if (!info.isFile()) {
    return { ok: false, code: 'request_not_regular' };
  }
  const read = await readFileBounded(path, maxAttachmentRequestBytes, {
    noFollow: true,
    verify: (opened) => Promise.resolve(opened.dev === info.dev && opened.ino === info.ino),
  });
  if (!read.ok) {
    return { ok: false, code: failureCode(read.failure) };
  }
  const request = readAttachmentRequest(Buffer.from(read.bytes).toString('utf8'));
  return request === undefined ? { ok: false, code: 'request_invalid' } : { ok: true, request };
}

type BoundedFailure = Extract<
  Awaited<ReturnType<typeof readFileBounded>>,
  { readonly ok: false }
>['failure'];

function failureCode(failure: BoundedFailure): string {
  switch (failure.kind) {
    case 'unreadable':
      return failure.errno === 'ELOOP' ? 'request_link' : 'request_unreadable';
    case 'not_regular_file':
      return 'request_not_regular';
    case 'empty':
      return 'request_empty';
    case 'too_large':
      return 'request_too_large';
    case 'changed':
      return 'request_changed';
  }
}
