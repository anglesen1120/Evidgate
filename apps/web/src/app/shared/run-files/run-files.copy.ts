// The words for a run's files: what each file is, where its upload stands and why it is withheld.

import type { RunArtifact } from '@evidgate/sdk';

import type { StatusTone } from '../ui/chips/status-pill.component';

type Kind = RunArtifact['kind'];
type State = RunArtifact['state'];
type Reason = NonNullable<RunArtifact['unavailable_reason']>;

export const KIND_LABELS: Readonly<Record<Kind, string>> = {
  trace: $localize`:@@shared.run-files.kind.trace:Trace`,
  video: $localize`:@@shared.run-files.kind.video:Video`,
  screenshot: $localize`:@@shared.run-files.kind.screenshot:Screenshot`,
  raw_report: $localize`:@@shared.run-files.kind.report:Report`,
  dom_snapshot: $localize`:@@shared.run-files.kind.dom-snapshot:DOM snapshot`,
  a11y_snapshot: $localize`:@@shared.run-files.kind.a11y-snapshot:Accessibility snapshot`,
  patch: $localize`:@@shared.run-files.kind.patch:Patch`,
  ui_hierarchy: $localize`:@@shared.run-files.kind.ui-hierarchy:UI hierarchy`,
  requirement_document: $localize`:@@shared.run-files.kind.requirement-document:Requirement document`,
  requirement_image: $localize`:@@shared.run-files.kind.requirement-image:Requirement image`,
};

export const STATES: Readonly<
  Record<State, { readonly label: string; readonly tone: StatusTone }>
> = {
  pending_upload: {
    label: $localize`:@@shared.run-files.state.pending-upload:Waiting for upload`,
    tone: 'warning',
  },
  uploaded: {
    label: $localize`:@@shared.run-files.state.uploaded:Being checked`,
    tone: 'warning',
  },
  ready: { label: $localize`:@@shared.run-files.state.ready:Ready`, tone: 'success' },
  rejected: { label: $localize`:@@shared.run-files.state.rejected:Rejected`, tone: 'danger' },
  pending_delete: {
    label: $localize`:@@shared.run-files.state.pending-delete:Being deleted`,
    tone: 'neutral',
  },
  deleted: { label: $localize`:@@shared.run-files.state.deleted:Deleted`, tone: 'neutral' },
};

export const REASONS: Readonly<Record<Reason, string>> = {
  not_ready: $localize`:@@shared.run-files.reason.not-ready:Not available until the upload is finished and checked.`,
  rejected: $localize`:@@shared.run-files.reason.rejected:The upload checks rejected this file.`,
  flagged: $localize`:@@shared.run-files.reason.flagged:Withheld because the secret scan flagged this file.`,
  deleted: $localize`:@@shared.run-files.reason.deleted:This file has been deleted.`,
};

export const RUN_FILES_COPY = {
  caption: $localize`:@@shared.run-files.caption:Stored files`,
  loading: $localize`:@@shared.run-files.loading:Loading files`,
  empty: $localize`:@@shared.run-files.empty:No files stored`,
  emptyRun: $localize`:@@shared.run-files.empty-run:Files that a runner or a report upload stores for this run show when you open this view again.`,
  emptyAttempt: $localize`:@@shared.run-files.empty-attempt:No file was stored for this attempt.`,
  file: $localize`:@@shared.run-files.column.file:File`,
  attempt: $localize`:@@shared.run-files.column.attempt:Attempt`,
  state: $localize`:@@shared.run-files.column.state:State`,
  size: $localize`:@@shared.run-files.column.size:Size`,
  access: $localize`:@@shared.run-files.column.access:Access`,
  fileId: $localize`:@@shared.run-files.file-id:File ID`,
  execution: $localize`:@@shared.run.attempts.execution:Execution`,
  runLevel: $localize`:@@shared.run-files.run-level:Not tied to an attempt`,
  sensitive: $localize`:@@shared.run-files.sensitive:Sensitive`,
  withheld: $localize`:@@shared.run-files.size-withheld:Withheld`,
  noSize: $localize`:@@shared.run-files.size-missing:Not provided`,
  unavailable: $localize`:@@shared.run-files.reason.unknown:Not available.`,
  gated: $localize`:@@shared.run-files.gated:This needs the artifact:read_sensitive permission.`,
  openReport: $localize`:@@shared.run-files.open-report:Open report`,
  openTrace: $localize`:@@shared.run-files.open-trace:Open trace`,
  download: $localize`:@@shared.run-files.download:Download`,
  preparing: $localize`:@@shared.run-files.preparing:Preparing the file…`,
  preparingAction: $localize`:@@shared.run-files.preparing-action:Preparing…`,
  opened: $localize`:@@shared.run-files.opened:Opened in a new tab.`,
  downloaded: $localize`:@@shared.run-files.downloaded:Download started. If nothing was downloaded, allow pop-ups for this site and try again.`,
  unopenable: $localize`:@@shared.run-files.unopenable:This file cannot be opened in the browser.`,
  unopenableHint: $localize`:@@shared.run-files.unopenable-hint:You can still download it.`,
  downloadFailed: $localize`:@@shared.run-files.download-failed:The file was not downloaded.`,
  blocked: $localize`:@@shared.run-files.blocked:The browser blocked the new tab.`,
  blockedHint: $localize`:@@shared.run-files.blocked-hint:Allow pop-ups for this site and try again.`,
} as const;
