// Reads of the run store: the background page walk, the header re-read, the release check and
// the one-page re-read of the active case. Every read aborts the previous one and ignores an
// answer from another run or page sequence.
import type { ManualRunCaseDto, ManualRunDetailDto } from '@evidgate/sdk';

import type { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import type { ReleasesDataService } from '../../../core/data/releases-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import {
  FIRST_PAGE_LIMIT,
  FOLLOW_PAGE_LIMIT,
  headerOf,
  isAccessLost,
  isRunClosed,
  releaseCheckOf,
  type ManualRunAnnouncement,
  type ManualRunCaseView,
  type RunHeader,
} from './manual-run.model';
import type { PageEntry, RunIo, RunState } from './manual-run-run.model';

/** What the read actions read and change on the run store. */
export interface ReadsHost {
  readonly data: ManualRunsDataService;
  readonly releases: ReleasesDataService;
  readonly io: RunIo;
  runId(): string | null;
  header(): RunHeader | null;
  activePosition(): number;
  total(): number;
  cases(): Readonly<Record<number, ManualRunCaseView>>;
  pagesError(): ApiError | null;
  patch(partial: Partial<RunState>): void;
  say(announcement: ManualRunAnnouncement): void;
  mergePage(entryIndex: number, rows: readonly ManualRunCaseDto[]): void;
  markClosedByOther(): void;
  refuseForeign(dto: ManualRunDetailDto): boolean;
}

export interface ReadActions {
  walk(): Promise<void>;
  rereadHeader(): Promise<void>;
  readRelease(runId: string, releaseId: string): Promise<void>;
  refreshCurrentPage(): Promise<boolean>;
}

async function walk(host: ReadsHost): Promise<void> {
  const runId = host.runId();
  if (runId === null) return;
  host.io.walkAbort?.abort();
  const abort = new AbortController();
  host.io.walkAbort = abort;
  const { signal } = abort;
  let cursor = host.io.nextCursor;
  if (cursor === null) {
    host.patch({ allLoaded: true, pagesError: null });
    return;
  }
  while (cursor !== null) {
    const used = cursor;
    try {
      const dto = await host.data.get(runId, { cursor: used, limit: FOLLOW_PAGE_LIMIT }, signal);
      if (signal.aborted || host.runId() !== runId || host.refuseForeign(dto)) return;
      const index = host.io.pages.push({ cursor: used, limit: FOLLOW_PAGE_LIMIT }) - 1;
      host.mergePage(index, dto.cases);
      host.io.nextCursor = dto.next_cursor;
      cursor = dto.next_cursor;
      if (cursor === null) {
        host.patch({ allLoaded: true, pagesError: null });
        if (host.io.waitingForAll) {
          host.io.waitingForAll = false;
          host.say({ kind: 'all-loaded', total: host.total() });
        }
      }
    } catch (error) {
      if (signal.aborted) return;
      if (!isApiRequestError(error)) throw error;
      host.patch({ pagesError: error.error });
      return;
    }
  }
}

async function rereadHeader(host: ReadsHost): Promise<void> {
  const runId = host.runId();
  if (runId === null) return;
  host.io.headerAbort?.abort();
  const abort = new AbortController();
  host.io.headerAbort = abort;
  const before = host.header();
  try {
    const dto = await host.data.get(runId, { limit: 1 }, abort.signal);
    if (abort.signal.aborted || host.runId() !== runId || host.refuseForeign(dto)) return;
    const header = headerOf(dto);
    host.patch({ header });
    if (header.releaseId !== null && header.releaseId !== before?.releaseId) {
      void readRelease(host, runId, header.releaseId);
    }
  } catch (error) {
    if (abort.signal.aborted) return;
    if (!isApiRequestError(error)) throw error;
    if (isAccessLost(error.error)) host.patch({ lost: true });
  }
}

async function readRelease(host: ReadsHost, runId: string, releaseId: string): Promise<void> {
  host.io.releaseAbort?.abort();
  const abort = new AbortController();
  host.io.releaseAbort = abort;
  host.patch({ releaseCheck: { kind: 'checking' } });
  const current = (): boolean =>
    !abort.signal.aborted && host.runId() === runId && host.header()?.releaseId === releaseId;
  try {
    const release = await host.releases.get(releaseId);
    if (!current()) return;
    host.patch({
      releaseCheck: releaseCheckOf({ name: release.name, state: release.state }, null),
    });
  } catch (error) {
    if (!current()) return;
    if (!isApiRequestError(error)) throw error;
    host.patch({ releaseCheck: releaseCheckOf(null, error.error) });
  }
}

/**
 * A save aborts the page read in flight so its older answer is never applied. The caller is
 * still waiting for the state after that save, so the read starts again from the new one.
 */
function retriesAfterSave(
  host: ReadsHost,
  abort: AbortController,
  runId: string,
  startedLoad: number,
  startedSave: number,
): boolean {
  return (
    host.io.refreshAbort === abort &&
    host.runId() === runId &&
    host.io.loadSeq === startedLoad &&
    host.io.saveSeq > startedSave
  );
}

async function refreshCurrentPage(host: ReadsHost): Promise<boolean> {
  const runId = host.runId();
  if (runId === null) return false;
  const entryIndex = host.io.casePage.get(host.activePosition()) ?? 0;
  const entry: PageEntry = host.io.pages[entryIndex] ?? { cursor: null, limit: FIRST_PAGE_LIMIT };
  const startedLoad = host.io.loadSeq;
  const query =
    entry.cursor === null ? { limit: entry.limit } : { cursor: entry.cursor, limit: entry.limit };
  for (;;) {
    host.io.refreshAbort?.abort();
    const abort = new AbortController();
    host.io.refreshAbort = abort;
    const { signal } = abort;
    const startedSave = host.io.saveSeq;
    try {
      const dto = await host.data.get(runId, query, signal);
      if (signal.aborted) {
        if (retriesAfterSave(host, abort, runId, startedLoad, startedSave)) continue;
        return false;
      }
      if (host.runId() !== runId || host.refuseForeign(dto)) return false;
      host.mergePage(entryIndex, dto.cases);
      const header = headerOf(dto);
      const wasClosed = host.header()?.state === 'closed';
      host.patch({
        header,
        ...(header.state === 'closed' && !wasClosed ? { closedByOther: true } : {}),
      });
      return true;
    } catch (error) {
      if (signal.aborted) {
        if (retriesAfterSave(host, abort, runId, startedLoad, startedSave)) continue;
        return false;
      }
      if (!isApiRequestError(error)) throw error;
      if (isRunClosed(error.error)) host.markClosedByOther();
      else if (isAccessLost(error.error)) host.patch({ lost: true });
      return false;
    }
  }
}

export function createReadActions(host: ReadsHost): ReadActions {
  return {
    walk: () => walk(host),
    rereadHeader: () => rereadHeader(host),
    readRelease: (runId, releaseId) => readRelease(host, runId, releaseId),
    refreshCurrentPage: () => refreshCurrentPage(host),
  };
}
