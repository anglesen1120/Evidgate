// The network half of `scripts pull`: which scripts are approved, and each one's approved
// text, checked against what the server says it is before anything touches the disk. A refusal
// names the script id only: no script text, hash or path is ever put in a message.
import { getGeneratedScriptRevision, listGeneratedScripts, type Client } from '@evidgate/sdk';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { callApi, type CallApiDeps } from '../callApi.js';
import { isRecord } from '../commands/catalogPushDiscovery.js';
import { CliError } from '../errors.js';
import { scriptMarkerPrefix } from '../generate/scriptId.js';
import { markerIds } from '../run/scriptMarkers.js';
import { serverErrorFromResponse, transportError } from '../serverError.js';

import { maxListedScripts, scriptHashPattern, scriptIdPattern } from './scriptList.js';

const pageSize = 100;
// 200 scripts fit in two pages; the rest is room for retired and unapproved rows the server may
// still return, so a cursor that never ends is the only way to run past it.
const maxPages = 100;

export interface ScriptApi {
  readonly client: Client;
  readonly projectId: string;
  readonly deps: CallApiDeps;
}

export interface DownloadedScript {
  readonly scriptId: string;
  readonly contentHash: string;
  readonly content: string;
}

function invalid(scriptId: string | undefined, reason: string): CliError {
  const subject = scriptId === undefined ? 'the script list' : `script ${scriptId}`;
  return new CliError(`${subject} ${reason}`, {
    code: 'script_download_invalid',
    hint: 'nothing was written; run evidgate scripts pull again, and report it if it repeats',
  });
}

/** The answer of one GET, or the refusal mapped to its server code (naming `scriptId`). */
function answerOf(
  result: { readonly data?: unknown; readonly error?: unknown; readonly response?: Response },
  scriptId: string | undefined,
): unknown {
  const response = result.response;
  if (response === undefined) {
    throw transportError(result.error);
  }
  if (response.ok) {
    return result.data;
  }
  const refusal = serverErrorFromResponse(result.error, response, {
    code: 'request_failed',
    message: `the script request failed (HTTP ${response.status})`,
  });
  throw new CliError(
    scriptId === undefined ? refusal.message : `script ${scriptId}: ${refusal.message}`,
    {
      code: refusal.code,
      ...(refusal.requestId === undefined ? {} : { requestId: refusal.requestId }),
      ...(refusal.details === undefined ? {} : { details: refusal.details }),
    },
  );
}

interface PageItem {
  readonly scriptId: string;
  readonly retired: boolean;
}

function parsePage(data: unknown): { items: PageItem[]; next: string | undefined } {
  if (!isRecord(data) || !Array.isArray(data['items'])) {
    throw invalid(undefined, 'answer is not a page of scripts');
  }
  const next = data['next_cursor'];
  if (next !== undefined && next !== null && (typeof next !== 'string' || next.length === 0)) {
    throw invalid(undefined, 'answer has a cursor that is not text');
  }
  const items = data['items'].map((item: unknown): PageItem => {
    const id = isRecord(item) ? item['script_id'] : undefined;
    if (!isRecord(item) || typeof id !== 'string' || !scriptIdPattern.test(id)) {
      throw invalid(undefined, 'answer has an entry without a script id');
    }
    return { scriptId: id, retired: item['state'] === 'retired' };
  });
  return { items, next: typeof next === 'string' ? next : undefined };
}

/** The ids of every approved, not retired script of the project, in server order. */
export async function listApprovedScriptIds(api: ScriptApi): Promise<readonly string[]> {
  const ids = new Set<string>();
  const cursors = new Set<string>();
  let cursor: string | undefined;
  for (let page = 0; page < maxPages; page += 1) {
    const result = await callApi(
      (signal) =>
        listGeneratedScripts({
          client: api.client,
          path: { p: api.projectId },
          query: {
            revision_state: 'approved',
            limit: pageSize,
            ...(cursor === undefined ? {} : { cursor }),
          },
          signal,
        }),
      { policy: 'replay-safe', deps: api.deps },
    );
    const { items, next } = parsePage(answerOf(result, undefined));
    for (const item of items) {
      if (!item.retired) ids.add(item.scriptId);
    }
    if (next === undefined) {
      if (ids.size > maxListedScripts) throw limitExceeded(ids.size);
      return [...ids];
    }
    if (cursors.has(next)) throw invalid(undefined, 'repeats a page cursor');
    cursors.add(next);
    cursor = next;
  }
  throw invalid(undefined, 'does not end');
}

function limitExceeded(count: number): CliError {
  return new CliError(
    `${count} approved scripts exceed the limit of ${maxListedScripts} per directory`,
    { code: 'script_limit', hint: 'pull a subset with --script <id>' },
  );
}

/** Refuses more than `maxListedScripts` named scripts before any request is made. */
export function assertWithinLimit(count: number): void {
  if (count > maxListedScripts) throw limitExceeded(count);
}

/**
 * The checks one answer must pass before it is written: its text hashes to the hash it names
 * and starts with this script's own marker line, which appears nowhere else.
 */
export function validateDownload(scriptId: string, data: unknown): DownloadedScript {
  if (!isRecord(data)) throw invalid(scriptId, 'answer is not a revision');
  const { content_hash: contentHash, content } = data;
  if (typeof contentHash !== 'string' || !scriptHashPattern.test(contentHash)) {
    throw invalid(scriptId, 'answer has no valid content hash');
  }
  if (typeof content !== 'string' || content.length === 0) {
    throw invalid(scriptId, 'answer has no text');
  }
  if (contentHashOf(Buffer.from(content, 'utf8')) !== contentHash) {
    throw invalid(scriptId, 'text does not match its content hash');
  }
  if (content.split('\n', 1)[0] !== `${scriptMarkerPrefix}${scriptId}`) {
    throw invalid(scriptId, 'text does not start with its own marker line');
  }
  if (markerIds(content).length !== 1) {
    throw invalid(scriptId, 'text carries more than one marker line');
  }
  return { scriptId, contentHash, content };
}

/** Downloads and checks every script; nothing is returned unless all of them pass. */
export async function downloadScripts(
  api: ScriptApi,
  scriptIds: readonly string[],
): Promise<readonly DownloadedScript[]> {
  const downloaded: DownloadedScript[] = [];
  for (const scriptId of scriptIds) {
    const result = await callApi(
      (signal) =>
        getGeneratedScriptRevision({
          client: api.client,
          path: { p: api.projectId, s: scriptId },
          signal,
        }),
      { policy: 'replay-safe', deps: api.deps },
    );
    downloaded.push(validateDownload(scriptId, answerOf(result, scriptId)));
  }
  return downloaded;
}
