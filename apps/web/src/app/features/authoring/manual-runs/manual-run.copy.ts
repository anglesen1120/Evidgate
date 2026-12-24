// Words of the run page: header, case list, pinned case, results, files, dialogs, summary.
// Status and state words live in `manual-runs.copy.ts`, which the list and create pages share.
import type { StatusTone } from '../../../shared/ui/chips/status-pill.component';
import type { ManualRunStatus } from './manual-runs.copy';
import type { FileProblemReason } from './manual-run.model';

/** The colour beside each status word; the word and icon carry the meaning. */
export const RUN_STATUS_TONES: Readonly<Record<ManualRunStatus, StatusTone>> = {
  passed: 'success',
  failed: 'danger',
  blocked: 'warning',
  skipped: 'neutral',
  not_executed: 'neutral',
};

export const RUN_PAGE_COPY = {
  loading: $localize`:@@authoring.manual-runs.run.loading:Loading the manual run…`,
  tabs: $localize`:@@authoring.manual-runs.run.tabs:Run views`,
  casesTab: $localize`:@@authoring.manual-runs.cases.tab:Cases`,
  summaryTab: $localize`:@@authoring.manual-runs.summary.tab:Summary`,
  changeRelease: $localize`:@@authoring.manual-runs.release.change:Change release`,
  closeRun: $localize`:@@authoring.manual-runs.close.action:Close run`,
  environment: $localize`:@@authoring.manual-runs.run.environment:Environment revision`,
  environmentId: $localize`:@@authoring.manual-runs.run.environment-id:Environment revision ID`,
  notSet: $localize`:@@authoring.manual-runs.run.not-set:Not set`,
  startedTitle: $localize`:@@authoring.manual-runs.create.started-title:Run started`,
  lostRight: $localize`:@@authoring.manual-runs.run.lost-right:Your role can no longer change this run.`,
  copyNote: $localize`:@@authoring.manual-runs.run.copy-note:Copy your note before leaving.`,
  conflictClosed: $localize`:@@authoring.manual-runs.conflict.closed:Someone closed this run. Your result was not saved.`,
  conflictDrafts: $localize`:@@authoring.manual-runs.conflict.closed-drafts:Someone closed this run. Your unsent work was not saved.`,
  conflictNothing: $localize`:@@authoring.manual-runs.conflict.closed-nothing:Someone closed this run.`,
  pagesFailed: $localize`:@@authoring.manual-runs.run.pages-failed:Could not load all cases`,
  notFoundCase: $localize`:@@authoring.manual-runs.case.not-in-run:This run has no case at that position.`,
  narrowReport: $localize`:@@authoring.manual-runs.report.wider-screen:A report is created on a wider screen.`,
};

export function startedText(cases: number, retired: number, notApproved: number): string {
  if (retired === 0 && notApproved === 0) {
    return cases === 1
      ? $localize`:@@authoring.manual-runs.create.started-all-one:Run started with 1 case. No case was left out.`
      : $localize`:@@authoring.manual-runs.create.started-all:Run started with ${cases}:count: cases. No case was left out.`;
  }
  return cases === 1
    ? $localize`:@@authoring.manual-runs.create.started-one:Run started with 1 case. Left out: ${retired}:retired: retired, ${notApproved}:notApproved: not approved.`
    : $localize`:@@authoring.manual-runs.create.started:Run started with ${cases}:count: cases. Left out: ${retired}:retired: retired, ${notApproved}:notApproved: not approved.`;
}

export const RUN_RELEASE_COPY = {
  checking: $localize`:@@authoring.manual-runs.release.view-checking:Checking the release…`,
  draft: $localize`:@@authoring.manual-runs.release.state-draft:Draft`,
  active: $localize`:@@authoring.manual-runs.release.state-active:Active`,
  unreadable: $localize`:@@authoring.manual-runs.release.view-unreadable:A release your role cannot read`,
  notFound: $localize`:@@authoring.manual-runs.release.view-not-found:The bound release was not found`,
  failed: $localize`:@@authoring.manual-runs.release.view-failed:Release details could not be read`,
};

export const RUN_CASE_LIST_COPY = {
  label: $localize`:@@authoring.manual-runs.rail.label:Cases in this run`,
  untitled: $localize`:@@authoring.manual-runs.case.untitled:Untitled case`,
  unsent: $localize`:@@authoring.manual-runs.rail.unsent:Unsent`,
  unconfirmed: $localize`:@@authoring.manual-runs.rail.unconfirmed:Not confirmed`,
  loading: $localize`:@@authoring.manual-runs.rail.loading:Loading cases…`,
  caption: $localize`:@@authoring.manual-runs.rail.caption:loaded cases`,
};

export const RUN_CASE_COPY = {
  preconditions: $localize`:@@authoring.manual-runs.case.preconditions:Preconditions`,
  steps: $localize`:@@authoring.manual-runs.case.steps:Steps`,
  action: $localize`:@@authoring.manual-runs.case.action:Action`,
  data: $localize`:@@authoring.manual-runs.case.data:Test data`,
  expected: $localize`:@@authoring.manual-runs.case.expected:Expected result`,
  noPreconditions: $localize`:@@authoring.manual-runs.case.no-preconditions:No preconditions.`,
  noSteps: $localize`:@@authoring.manual-runs.case.no-steps:No steps.`,
  unreadable: $localize`:@@authoring.manual-runs.case.unreadable:Part of this case cannot be shown.`,
  loading: $localize`:@@authoring.manual-runs.case.loading:Loading the case…`,
  back: $localize`:@@authoring.manual-runs.case.back:Back to case list`,
  previous: $localize`:@@authoring.manual-runs.case.previous:Previous`,
  next: $localize`:@@authoring.manual-runs.case.next:Next`,
  nextOpen: $localize`:@@authoring.manual-runs.case.next-open:Next without result`,
};

export function casePosition(position: number, total: number, version: number): string {
  return $localize`:@@authoring.manual-runs.case.position:Case ${position}:position: of ${total}:total: · version ${version}:version:`;
}

export const RUN_RESULT_COPY = {
  latest: $localize`:@@authoring.manual-runs.result.latest:Latest result (earlier ones are kept)`,
  executor: $localize`:@@authoring.manual-runs.result.executed-by:Recorded by`,
  executorId: $localize`:@@authoring.manual-runs.result.executor-id:Executor ID`,
  executedAt: $localize`:@@authoring.manual-runs.result.executed-at:Recorded at`,
  note: $localize`:@@authoring.manual-runs.result.note:Note`,
  files: $localize`:@@authoring.manual-runs.result.files:Files`,
  record: $localize`:@@authoring.manual-runs.result.record:Record result`,
  correct: $localize`:@@authoring.manual-runs.result.correct:Correct the result`,
  correctHint: $localize`:@@authoring.manual-runs.result.correct-hint:A correction adds a new result.`,
  noteOptional: $localize`:@@authoring.manual-runs.result.note-optional:Note (optional)`,
  unknown: $localize`:@@authoring.manual-runs.result.unknown:We don't know whether this result was saved.`,
  reread: $localize`:@@authoring.manual-runs.action.reread:Re-read the case`,
  artifactUnavailable: $localize`:@@authoring.manual-runs.result.artifact-unavailable:A file can no longer be used. Nothing was saved.`,
  idempotencyConflict: $localize`:@@authoring.manual-runs.result.idempotency-conflict:This attempt cannot be repeated.`,
  refused: $localize`:@@authoring.manual-runs.result.refused:The result was not saved.`,
  stillSaving: $localize`:@@authoring.manual-runs.result.still-saving:Still saving`,
  confirmFirst: $localize`:@@authoring.manual-runs.result.confirm-first:Check the unconfirmed result first.`,
  barLabel: $localize`:@@authoring.manual-runs.bar.label:Record a result`,
  navLabel: $localize`:@@authoring.manual-runs.bar.nav:Move between cases`,
};

export function noteTooLong(max: number): string {
  return $localize`:@@authoring.manual-runs.result.note-too-long:The note is longer than ${max}:max: characters.`;
}

export function savingText(status: string): string {
  return $localize`:@@authoring.manual-runs.result.saving:Saving ${status}:status:`;
}

export function savedText(status: string, notExecuted: number): string {
  return $localize`:@@authoring.manual-runs.result.saved-count:Saved: ${status}:status:. ${notExecuted}:count: not executed.`;
}

export function waitForFiles(count: number): string {
  return count === 1
    ? $localize`:@@authoring.manual-runs.files.wait-one:Wait for or remove 1 file.`
    : $localize`:@@authoring.manual-runs.files.wait:Wait for or remove ${count}:count: files.`;
}

export const RUN_FILE_COPY = {
  tray: $localize`:@@authoring.manual-runs.files.tray:Files for the next result`,
  add: $localize`:@@authoring.manual-runs.files.add:Add files`,
  limit: $localize`:@@authoring.manual-runs.files.limit:You can attach at most 10 files to one result.`,
  preparing: $localize`:@@authoring.manual-runs.files.preparing:Preparing`,
  uploading: $localize`:@@authoring.manual-runs.files.uploading:Uploading`,
  checking: $localize`:@@authoring.manual-runs.files.checking:Checking the file`,
  scanPending: $localize`:@@authoring.manual-runs.files.scan-pending:Ready. Security scan pending; you can record now.`,
  ready: $localize`:@@authoring.manual-runs.files.ready:Ready`,
  refused: $localize`:@@authoring.manual-runs.files.refused:Refused`,
  failed: $localize`:@@authoring.manual-runs.files.failed:Upload failed`,
  expired: $localize`:@@authoring.manual-runs.files.expired:The upload link expired`,
  unavailable: $localize`:@@authoring.manual-runs.files.unavailable:No longer usable`,
  cancel: $localize`:@@authoring.manual-runs.files.cancel:Cancel`,
  remove: $localize`:@@authoring.manual-runs.files.remove:Remove`,
  screenshot: $localize`:@@authoring.manual-runs.files.kind-screenshot:Screenshot`,
  video: $localize`:@@authoring.manual-runs.files.kind-video:Video`,
  trace: $localize`:@@authoring.manual-runs.files.kind-trace:Trace`,
  unnamed: $localize`:@@authoring.manual-runs.files.unnamed:Unnamed file`,
  available: $localize`:@@authoring.manual-runs.files.available:Available`,
  scanning: $localize`:@@authoring.manual-runs.files.scanning:Security scan in progress`,
  flagged: $localize`:@@authoring.manual-runs.files.flagged:Blocked by the security scan`,
  gone: $localize`:@@authoring.manual-runs.files.gone:Expired`,
  unfinished: $localize`:@@authoring.manual-runs.files.unfinished:Not finished`,
  download: $localize`:@@authoring.manual-runs.files.download:Download`,
  refreshCase: $localize`:@@authoring.manual-runs.files.refresh-case:Refresh case`,
  sensitive: $localize`:@@authoring.manual-runs.files.sensitive:Your role cannot download this sensitive file.`,
  notAvailableYet: $localize`:@@authoring.manual-runs.files.not-yet:Not available yet`,
  downloadFailed: $localize`:@@authoring.manual-runs.files.download-failed:The download could not be started. Try again.`,
  downloadStarted: $localize`:@@authoring.manual-runs.files.download-started:The download was started in a new tab. Check your browser downloads.`,
};

const FILE_PROBLEMS: Readonly<Record<FileProblemReason, string>> = {
  empty: $localize`:@@authoring.manual-runs.files.empty:The file is empty.`,
  too_large: $localize`:@@authoring.manual-runs.files.too-large:The file is too large.`,
  type_not_allowed: $localize`:@@authoring.manual-runs.files.type:This file type is not allowed.`,
  kind_disabled: $localize`:@@authoring.manual-runs.files.kind-off:This kind of file is turned off.`,
  checksum: $localize`:@@authoring.manual-runs.files.checksum:The checksum did not match.`,
  size_out_of_range: $localize`:@@authoring.manual-runs.files.size:The file size is not allowed.`,
  quota: $localize`:@@authoring.manual-runs.files.quota:The storage quota is used up.`,
  rate_limited: $localize`:@@authoring.manual-runs.files.rate-limited:Too many requests. Try again later.`,
  rejected: $localize`:@@authoring.manual-runs.files.rejected:The file was rejected.`,
  expired: $localize`:@@authoring.manual-runs.files.expired-reason:Upload it again.`,
  unavailable: $localize`:@@authoring.manual-runs.files.unavailable-reason:Remove it or upload it again.`,
  forbidden: $localize`:@@authoring.manual-runs.files.forbidden:Your role cannot upload files.`,
  unreadable: $localize`:@@authoring.manual-runs.files.unreadable:This file could not be read. Check that it still exists, then retry or remove it.`,
  failed: $localize`:@@authoring.manual-runs.files.failed-reason:Check the connection and retry.`,
};

export function fileProblemText(reason: FileProblemReason): string {
  return FILE_PROBLEMS[reason];
}

export function fileRemoveName(name: string): string {
  return $localize`:@@authoring.manual-runs.files.remove-name:Remove ${name}:name:`;
}

export function fileCancelName(name: string): string {
  return $localize`:@@authoring.manual-runs.files.cancel-name:Cancel upload of ${name}:name:`;
}

export function fileRetryName(name: string): string {
  return $localize`:@@authoring.manual-runs.files.retry-name:Retry ${name}:name:`;
}

export function fileDownloadName(name: string): string {
  return $localize`:@@authoring.manual-runs.files.download-name:Download ${name}:name:`;
}

export function fileProgressName(name: string): string {
  return $localize`:@@authoring.manual-runs.files.progress-name:Upload progress of ${name}:name:`;
}

export function fileReadyAnnouncement(name: string): string {
  return $localize`:@@authoring.manual-runs.files.announce-ready:${name}:name:: ready`;
}

export function fileRefusedAnnouncement(name: string, reason: string): string {
  return $localize`:@@authoring.manual-runs.files.announce-refused:${name}:name:: refused: ${reason}:reason:`;
}

export function fileFailedAnnouncement(name: string): string {
  return $localize`:@@authoring.manual-runs.files.announce-failed:${name}:name:: upload failed`;
}

export const RUN_KEYS_COPY = {
  label: $localize`:@@authoring.manual-runs.keys.label:Keyboard shortcuts`,
  toggle: $localize`:@@authoring.manual-runs.keys.toggle:Single-key shortcuts`,
  note: $localize`:@@authoring.manual-runs.keys.note:Note`,
  attach: $localize`:@@authoring.manual-runs.keys.attach:Add files`,
  heading: $localize`:@@authoring.manual-runs.keys.back:Esc in the note goes back to the case`,
};

export const RUN_CLOSE_COPY = {
  title: $localize`:@@authoring.manual-runs.close.title:Close this run?`,
  final: $localize`:@@authoring.manual-runs.close.final:Closing is final. Results cannot be added or changed afterwards.`,
  noResults: $localize`:@@authoring.manual-runs.close.no-results:No case has a result.`,
  boundUnnamed: $localize`:@@authoring.manual-runs.close.bound-unnamed:Bound to a release.`,
  separate: $localize`:@@authoring.manual-runs.close.separate:The release decision is made separately.`,
  unbound: $localize`:@@authoring.manual-runs.close.unbound:Not bound to a release: usable in reports, not release evidence.`,
  confirm: $localize`:@@authoring.manual-runs.close.action:Close run`,
  busy: $localize`:@@authoring.manual-runs.close.busy:Closing`,
  cancel: $localize`:@@authoring.manual-runs.close.cancel:Cancel`,
  countsLoading: $localize`:@@authoring.manual-runs.close.counts-loading:Loading counts…`,
  countsFailed: $localize`:@@authoring.manual-runs.close.counts-failed:The counts could not be read.`,
  releaseDraft: $localize`:@@authoring.manual-runs.close.release-draft:The release is a draft. Nothing was closed.`,
  releaseMissing: $localize`:@@authoring.manual-runs.close.release-missing:The release was not found. Nothing was closed.`,
  refused: $localize`:@@authoring.manual-runs.close.refused:The run was not closed.`,
  unknown: $localize`:@@authoring.manual-runs.close.unknown:We don't know whether the run was closed.`,
  done: $localize`:@@authoring.manual-runs.close.done:Run closed.`,
};

export function boundTo(name: string): string {
  return $localize`:@@authoring.manual-runs.close.bound:Bound to ${name}:name:.`;
}

export function unsentCases(count: number): string {
  return count === 1
    ? $localize`:@@authoring.manual-runs.close.unsent-one:Unsent notes or files on 1 case will not be included.`
    : $localize`:@@authoring.manual-runs.close.unsent:Unsent notes or files on ${count}:count: cases will not be included.`;
}

export const RUN_BIND_COPY = {
  releaseId: $localize`:@@authoring.manual-runs.release.bind-id:Release ID`,
  bind: $localize`:@@authoring.manual-runs.release.bind:Bind release`,
  binding: $localize`:@@authoring.manual-runs.release.binding:Binding`,
  cancel: $localize`:@@authoring.manual-runs.close.cancel:Cancel`,
  notActive: $localize`:@@authoring.manual-runs.release.not-active:This release is not active. Nothing changed.`,
  notFound: $localize`:@@authoring.manual-runs.release.missing:No release with this ID. Nothing changed.`,
  refused: $localize`:@@authoring.manual-runs.release.bind-refused:The release was not bound.`,
  unknown: $localize`:@@authoring.manual-runs.release.bind-unknown:We don't know whether the release was bound.`,
  done: $localize`:@@authoring.manual-runs.release.bound-done:Release bound.`,
};

export const RUN_RECEIPT_COPY = {
  title: $localize`:@@authoring.manual-runs.receipt.title:Closed`,
  cases: $localize`:@@authoring.manual-runs.receipt.cases:Cases`,
  withoutResult: $localize`:@@authoring.manual-runs.receipt.without-result:Without result`,
  revision: $localize`:@@authoring.manual-runs.receipt.revision:Evidence revision`,
  hash: $localize`:@@authoring.manual-runs.receipt.hash:Content hash`,
  createReport: $localize`:@@authoring.manual-runs.report.create:Create report`,
};

export const RUN_UNSENT_COPY = {
  title: $localize`:@@authoring.manual-runs.unsent.title:Not saved`,
  chosen: $localize`:@@authoring.manual-runs.unsent.status:Chosen result`,
  note: $localize`:@@authoring.manual-runs.result.note:Note`,
  files: $localize`:@@authoring.manual-runs.result.files:Files`,
};

export function unsentCaseTitle(position: number): string {
  return $localize`:@@authoring.manual-runs.unsent.case:Case ${position}:position:`;
}

export const RUN_SUMMARY_COPY = {
  loading: $localize`:@@authoring.manual-runs.summary.loading:Loading the summary…`,
  provisional: $localize`:@@authoring.manual-runs.summary.provisional:Provisional: the run is open and is not part of coverage or reports.`,
  totals: $localize`:@@authoring.manual-runs.summary.totals:Totals`,
  byNode: $localize`:@@authoring.manual-runs.summary.by-node:By feature node`,
  byRequirement: $localize`:@@authoring.manual-runs.summary.by-requirement:By requirement`,
  node: $localize`:@@authoring.manual-runs.summary.node:Feature node`,
  requirement: $localize`:@@authoring.manual-runs.summary.requirement:Requirement`,
  double: $localize`:@@authoring.manual-runs.summary.double:A case linked to two requirements is counted in both rows and once in the totals.`,
  noRequirement: $localize`:@@authoring.manual-runs.summary.no-requirement:No requirement is linked to these cases.`,
  noNode: $localize`:@@authoring.manual-runs.summary.no-node:No feature node holds these cases.`,
  stale: $localize`:@@authoring.manual-runs.summary.stale:Could not refresh`,
  coverage: $localize`:@@authoring.manual-runs.summary.coverage:Coverage`,
};

export function coverageName(title: string): string {
  return $localize`:@@authoring.manual-runs.summary.coverage-name:Coverage of ${title}:title:`;
}

export const RUN_LEAVE_COPY = {
  title: $localize`:@@authoring.manual-runs.leave.title:Leave with unsent work?`,
  description: $localize`:@@authoring.manual-runs.leave.description:Notes and files you have not sent exist only in this tab.`,
  stay: $localize`:@@authoring.manual-runs.leave.stay:Stay on this run`,
  leave: $localize`:@@authoring.manual-runs.leave.leave:Leave and discard`,
};

export function caseAnnouncement(
  position: number,
  total: number,
  title: string,
  status: string,
): string {
  return $localize`:@@authoring.manual-runs.announce.case:Case ${position}:position: of ${total}:total:: ${title}:title:. ${status}:status:.`;
}

export function allLoadedAnnouncement(total: number): string {
  return $localize`:@@authoring.manual-runs.announce.all-loaded:All ${total}:total: cases loaded.`;
}

export const RUN_ANNOUNCE_COPY = {
  stillLoading: $localize`:@@authoring.manual-runs.announce.still-loading:Still loading cases`,
  noOpenCase: $localize`:@@authoring.manual-runs.announce.no-open:Every case has a result.`,
};
