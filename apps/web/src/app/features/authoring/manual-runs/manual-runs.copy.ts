import type { ManualOutcomeCountsDto, ManualRunSummaryDto } from '@evidgate/sdk';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type { RefCheck } from './manual-run.model';
import type { StatusTone } from '../../../shared/ui/chips/status-pill.component';

export type ManualRunState = ManualRunSummaryDto['state'];
/** One bucket of the counts answer; `total` is not a status. */
export type ManualRunStatus = Exclude<keyof ManualOutcomeCountsDto, 'total'>;

export const MANUAL_RUN_STATUSES: readonly ManualRunStatus[] = [
  'passed',
  'failed',
  'blocked',
  'skipped',
  'not_executed',
];

export const MANUAL_RUN_STATUS_LABELS: Readonly<Record<ManualRunStatus, string>> = {
  passed: $localize`:@@authoring.manual-runs.status.passed:Passed`,
  failed: $localize`:@@authoring.manual-runs.status.failed:Failed`,
  blocked: $localize`:@@authoring.manual-runs.status.blocked:Blocked`,
  skipped: $localize`:@@authoring.manual-runs.status.skipped:Skipped`,
  not_executed: $localize`:@@authoring.manual-runs.status.not-executed:Not executed`,
};

export const MANUAL_RUN_STATE_LABELS: Readonly<Record<ManualRunState, string>> = {
  open: $localize`:@@authoring.manual-runs.state.open:Open`,
  closed: $localize`:@@authoring.manual-runs.state.closed:Closed`,
};

export const MANUAL_RUN_STATE_TONES: Readonly<Record<ManualRunState, StatusTone>> = {
  open: 'info',
  closed: 'neutral',
};

/** Words the list, the create page and the run page share. */
export const MANUAL_RUN_COPY = {
  name: $localize`:@@authoring.manual-runs.field.name:Name`,
  build: $localize`:@@authoring.manual-runs.field.build:Build label`,
  state: $localize`:@@authoring.manual-runs.field.state:State`,
  results: $localize`:@@authoring.manual-runs.field.results:Results`,
  release: $localize`:@@authoring.manual-runs.field.release:Release`,
  releaseBound: $localize`:@@authoring.manual-runs.release.bound:Bound to a release`,
  releaseUnbound: $localize`:@@authoring.manual-runs.release.unbound:Not bound`,
  opened: $localize`:@@authoring.manual-runs.field.opened:Opened`,
  closedAt: $localize`:@@authoring.manual-runs.field.closed:Closed at`,
  total: $localize`:@@authoring.manual-runs.counts.total:Total`,
  retry: $localize`:@@authoring.manual-runs.action.retry:Retry`,
  readOnly: $localize`:@@authoring.manual-runs.list.read-only:Your role can view manual runs but cannot change them.`,
  startManualRun: $localize`:@@authoring.manual-runs.create.action-entry:Start manual run`,
  manualRuns: $localize`:@@authoring.manual-runs.list.title:Manual runs`,
};

export const MANUAL_RUN_LIST_COPY = {
  description: $localize`:@@authoring.manual-runs.list.description:Run test cases by hand against a named build.`,
  newRun: $localize`:@@authoring.manual-runs.list.new:New manual run`,
  empty: $localize`:@@authoring.manual-runs.list.empty:No manual runs yet`,
  refresh: $localize`:@@authoring.manual-runs.list.refresh:Refresh`,
  loading: $localize`:@@authoring.manual-runs.list.loading:Loading manual runs…`,
  notClosed: $localize`:@@authoring.manual-runs.list.not-closed:Not closed`,
  pageFailed: $localize`:@@authoring.manual-runs.list.page-failed:Could not load the manual run page`,
  stalled: $localize`:@@authoring.manual-runs.list.stalled:The run list did not advance. Try again.`,
  unresolved: $localize`:@@authoring.manual-runs.list.unresolved:The request did not complete. Try again.`,
};

export const MANUAL_RUN_CREATE_COPY = {
  title: $localize`:@@authoring.manual-runs.create.title:New manual run`,
  submit: $localize`:@@authoring.manual-runs.create.submit:Start run`,
  starting: $localize`:@@authoring.manual-runs.create.starting:Starting run`,
  cancel: $localize`:@@authoring.manual-runs.create.cancel:Cancel`,
  refused: $localize`:@@authoring.manual-runs.create.refused:Your role cannot start a manual run.`,
  sectionRun: $localize`:@@authoring.manual-runs.create.section-run:Run`,
  sectionCases: $localize`:@@authoring.manual-runs.create.section-cases:Cases`,
  sectionOptional: $localize`:@@authoring.manual-runs.create.section-optional:Optional`,
  mode: $localize`:@@authoring.manual-runs.create.mode:Take cases from`,
  modeNode: $localize`:@@authoring.manual-runs.create.mode.node:Feature node`,
  modeRequirements: $localize`:@@authoring.manual-runs.create.mode.requirements:Requirements`,
  modeCases: $localize`:@@authoring.manual-runs.create.mode.cases:Chosen cases`,
  nodeHint: $localize`:@@authoring.manual-runs.create.node-hint:Choose one node. Its whole branch is taken.`,
  nodeChosen: $localize`:@@authoring.manual-runs.create.node-chosen:Chosen node`,
  environmentId: $localize`:@@authoring.manual-runs.create.env-id:Environment revision ID (optional)`,
  releaseId: $localize`:@@authoring.manual-runs.create.release-id:Release ID (optional)`,
  emptyOrLarge: $localize`:@@authoring.manual-runs.create.empty-or-large:No approved case in this selection, or more than 500. Nothing was created.`,
  releaseNotActive: $localize`:@@authoring.manual-runs.create.release-not-active:This release is not active. Choose an active release.`,
  notFound: $localize`:@@authoring.manual-runs.create.not-found:Something you chose was not found. Nothing was created.`,
  failed: $localize`:@@authoring.manual-runs.create.failed:The run could not be started. Your choices are kept.`,
  unknown: $localize`:@@authoring.manual-runs.create.unknown:The run may or may not have been created.`,
  checkList: $localize`:@@authoring.manual-runs.create.check-list:Check the run list before starting again.`,
  goList: $localize`:@@authoring.manual-runs.create.go-list:Open the run list`,
  needName: $localize`:@@authoring.manual-runs.create.need-name:Enter a name.`,
  needBuild: $localize`:@@authoring.manual-runs.create.need-build:Enter a build label.`,
  needNode: $localize`:@@authoring.manual-runs.create.need-node:Choose a feature node.`,
  needRequirements: $localize`:@@authoring.manual-runs.create.need-requirements:Choose at least one requirement.`,
  needCases: $localize`:@@authoring.manual-runs.create.need-cases:Choose at least one case.`,
  prefillMissing: $localize`:@@authoring.manual-runs.create.prefill-missing:The preselected item was not found or is not visible.`,
  prefillFailed: $localize`:@@authoring.manual-runs.create.prefill-failed:The preselected item could not be read. Choose it below.`,
  invalidValue: $localize`:@@authoring.manual-runs.create.invalid:The server refused this value.`,
};

export const manualRunTooLong = (max: number): string =>
  $localize`:@@authoring.manual-runs.create.too-long:Use at most ${max}:max: characters.`;
export const manualRunSelected = (count: number, max: number): string =>
  $localize`:@@authoring.manual-runs.create.selected:${count}:count: of ${max}:max: selected`;
export const manualRunMoreLoaded = (count: number): string =>
  $localize`:@@authoring.manual-runs.cases.more-loaded:${count}:count: more loaded`;
export const manualRunLimit = (max: number): string =>
  $localize`:@@authoring.manual-runs.create.limit:You can choose at most ${max}:max:.`;

export const MANUAL_RUN_CASE_COPY = {
  label: $localize`:@@authoring.manual-runs.cases.label:Cases to run`,
  search: $localize`:@@authoring.manual-runs.cases.search:Search approved cases`,
  selectShown: $localize`:@@authoring.manual-runs.cases.select-shown:Select shown`,
  clear: $localize`:@@authoring.manual-runs.cases.clear:Clear`,
  loadMore: $localize`:@@authoring.manual-runs.cases.load-more:Load more`,
  loading: $localize`:@@authoring.manual-runs.cases.loading:Loading cases…`,
  empty: $localize`:@@authoring.manual-runs.cases.empty:No approved case matches.`,
  failed: $localize`:@@authoring.manual-runs.cases.failed:Cases could not be loaded.`,
};

export const MANUAL_RUN_REFERENCE_COPY = {
  check: $localize`:@@authoring.manual-runs.reference.check:Check`,
  checking: $localize`:@@authoring.manual-runs.reference.checking:Checking…`,
  notFound: $localize`:@@authoring.manual-runs.reference.not-found:Nothing with this ID in this project.`,
  unreadable: $localize`:@@authoring.manual-runs.reference.unreadable:Your role cannot read this. The server still checks it.`,
  failed: $localize`:@@authoring.manual-runs.reference.failed:Could not check.`,
  invalid: $localize`:@@authoring.manual-runs.reference.invalid:Enter a valid ID.`,
  hint: $localize`:@@authoring.manual-runs.reference.hint:Paste the ID, then check it.`,
  active: $localize`:@@authoring.manual-runs.release.active:Active`,
  draft: $localize`:@@authoring.manual-runs.release.draft:Draft. A draft release cannot be bound.`,
};

/** What a finished or running check says; empty while nothing was checked. */
export function referenceSentence(
  check: RefCheck,
  draftWords = MANUAL_RUN_REFERENCE_COPY.draft,
): string {
  const copy = MANUAL_RUN_REFERENCE_COPY;
  const label = escapeFormatChars(check.label ?? '');
  switch (check.kind) {
    case 'idle':
      return '';
    case 'checking':
      return copy.checking;
    case 'active':
      return `${label} · ${copy.active}`;
    case 'draft':
      return `${label} · ${draftWords}`;
    case 'environment':
      return label;
    case 'not-found':
      return copy.notFound;
    case 'unreadable':
      return copy.unreadable;
    case 'failed':
      return copy.failed;
  }
}
