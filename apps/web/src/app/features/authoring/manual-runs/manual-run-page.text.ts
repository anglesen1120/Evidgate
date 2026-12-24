// The run page's words for the typed values the stores emit, and the reader of the create page's
// router state.
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import {
  allLoadedAnnouncement,
  caseAnnouncement,
  fileFailedAnnouncement,
  fileProblemText,
  fileReadyAnnouncement,
  fileRefusedAnnouncement,
  noteTooLong,
  RUN_ANNOUNCE_COPY,
  RUN_BIND_COPY,
  RUN_CASE_LIST_COPY,
  RUN_CLOSE_COPY,
  RUN_FILE_COPY,
  RUN_PAGE_COPY,
  RUN_RESULT_COPY,
  savedText,
  savingText,
  waitForFiles,
} from './manual-run.copy';
import {
  NOTE_MAX,
  type FileItem,
  type ManualRunAnnouncement,
  type RecordBlock,
} from './manual-run.model';

/** `files` are every staged file, so a refused one can be named with its reason. */
export function announcementText(
  announcement: ManualRunAnnouncement,
  files: readonly FileItem[],
): string {
  switch (announcement.kind) {
    case 'case':
      return caseAnnouncement(
        announcement.position,
        announcement.total,
        escapeFormatChars(announcement.title || RUN_CASE_LIST_COPY.untitled),
        MANUAL_RUN_STATUS_LABELS[announcement.status ?? 'not_executed'],
      );
    case 'sending':
      return savingText(MANUAL_RUN_STATUS_LABELS[announcement.status]);
    case 'saved':
      return savedText(MANUAL_RUN_STATUS_LABELS[announcement.status], announcement.notExecuted);
    case 'refused':
      return RUN_RESULT_COPY.refused;
    case 'run-closed':
      return RUN_PAGE_COPY.conflictClosed;
    case 'unknown':
      return RUN_RESULT_COPY.unknown;
    case 'file': {
      const name = escapeFormatChars(announcement.name);
      if (announcement.state === 'ready') return fileReadyAnnouncement(name);
      if (announcement.state === 'failed') return fileFailedAnnouncement(name);
      const refused = files.find(
        (file) => file.name === announcement.name && file.phase === 'refused',
      );
      return fileRefusedAnnouncement(name, fileProblemText(refused?.problem?.reason ?? 'rejected'));
    }
    case 'download-started':
      return RUN_FILE_COPY.downloadStarted;
    case 'bound':
      return RUN_BIND_COPY.done;
    case 'closed':
      return RUN_CLOSE_COPY.done;
    case 'all-loaded':
      return allLoadedAnnouncement(announcement.total);
    case 'still-saving':
      return RUN_RESULT_COPY.stillSaving;
    case 'still-loading':
      return RUN_ANNOUNCE_COPY.stillLoading;
  }
}

/** Why a result press must wait, as the bar shows it and the page says it. */
export function blockText(block: RecordBlock): string {
  switch (block.kind) {
    case 'files':
      return waitForFiles(block.count);
    case 'note-too-long':
      return noteTooLong(NOTE_MAX);
    case 'sending':
      return RUN_RESULT_COPY.stillSaving;
    case 'unconfirmed':
      return RUN_RESULT_COPY.confirmFirst;
  }
}

export interface CreatedRun {
  readonly caseCount: number;
  readonly retired: number;
  readonly notApproved: number;
}

/** Reads `history.state.created`; anything else there is ignored. */
export function createdRunFrom(state: unknown): CreatedRun | null {
  if (typeof state !== 'object' || state === null || !('created' in state)) return null;
  const created = state.created;
  if (typeof created !== 'object' || created === null) return null;
  if (!('caseCount' in created) || !('retired' in created) || !('notApproved' in created))
    return null;
  const { caseCount, retired, notApproved } = created;
  return typeof caseCount === 'number' &&
    typeof retired === 'number' &&
    typeof notApproved === 'number'
    ? { caseCount, retired, notApproved }
    : null;
}
