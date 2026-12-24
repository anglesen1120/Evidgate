import type { CaseImportMappingDto } from '@evidgate/sdk';

import type { MappingRefusal } from '../../../core/data/case-import-mappings-data.service';
import type { MappingState } from './case-mapping.store';

export const MAPPING_COPY = {
  title: $localize`:@@catalog.mappings.title:Mapping resolution`,
  description: $localize`:@@catalog.mappings.description:Test identities reported by imported results, and the test cases they stand for.`,
  bindingNote: $localize`:@@catalog.mappings.binding-note:A binding is used for later imports. It does not change results that were already received.`,
  backToCatalog: $localize`:@@catalog.mappings.back:Test catalog`,
  queue: $localize`:@@catalog.mappings.queue:Imported identities`,
  stateFilter: $localize`:@@catalog.mappings.state-filter:Mapping state`,
  loading: $localize`:@@catalog.mappings.loading:Loading imported identities`,
  identity: $localize`:@@catalog.mappings.identity:Imported identity`,
  name: $localize`:@@catalog.mappings.name:Reported name`,
  suite: $localize`:@@catalog.mappings.suite:Reported suite`,
  noSuite: $localize`:@@catalog.mappings.no-suite:The report names no suite`,
  producer: $localize`:@@catalog.mappings.producer:Producer`,
  state: $localize`:@@catalog.mappings.state:State`,
  decision: $localize`:@@catalog.mappings.decision:Suggested or bound case`,
  suggested: $localize`:@@catalog.mappings.suggested:Suggested case`,
  noSuggestion: $localize`:@@catalog.mappings.no-suggestion:No suggested case`,
  boundCase: $localize`:@@catalog.mappings.bound-case:Bound case`,
  dismissed: $localize`:@@catalog.mappings.dismissed:Dismissed`,
  firstSeenRun: $localize`:@@catalog.mappings.first-seen-run:First seen in run`,
  recorded: $localize`:@@catalog.mappings.recorded:Recorded`,
  resolvedAt: $localize`:@@catalog.mappings.resolved-at:Decided`,
  mappingId: $localize`:@@catalog.mappings.mapping-id:Mapping ID`,
  actions: $localize`:@@catalog.mappings.actions:Actions`,
  linked: $localize`:@@catalog.mappings.linked:Linked mapping`,
  readOnly: $localize`:@@catalog.mappings.read-only:Read-only: case:write is required to resolve or dismiss a mapping.`,
  clearFilters: $localize`:@@catalog.mappings.empty.clear:Clear filters`,
  highlightMissingTitle: $localize`:@@catalog.mappings.highlight-missing.title:The linked mapping is not on this page`,
  highlightMissing: $localize`:@@catalog.mappings.highlight-missing.description:Only the rows of this page were checked. It may be on another page or in another state.`,
  highlightClear: $localize`:@@catalog.mappings.highlight-missing.clear:Remove the link`,
  reviewTitle: $localize`:@@catalog.mappings.dialog.review-title:Resolve imported identity`,
  viewTitle: $localize`:@@catalog.mappings.dialog.view-title:Imported identity`,
  close: $localize`:@@catalog.mappings.dialog.close:Close`,
  pickCase: $localize`:@@catalog.mappings.dialog.pick-case:Bind to a test case`,
  bind: $localize`:@@catalog.mappings.dialog.bind:Bind to case`,
  dismiss: $localize`:@@catalog.mappings.dialog.dismiss:Dismiss identity`,
  keep: $localize`:@@catalog.mappings.dialog.keep:Keep identity`,
  dismissQuestion: $localize`:@@catalog.mappings.dialog.dismiss-question:Dismiss this identity?`,
  dismissEffect: $localize`:@@catalog.mappings.dialog.dismiss-effect:It will stand for no test case. No result or evidence is removed. You can still bind it later from the decided list.`,
  submitting: $localize`:@@catalog.mappings.dialog.submitting:Sending the decision…`,
  nothingSelected: $localize`:@@catalog.mappings.dialog.nothing-selected:No case selected`,
  selected: $localize`:@@catalog.mappings.dialog.selected:Selected case`,
  noWrite: $localize`:@@catalog.mappings.dialog.no-write:You can read mappings but not decide them. Deciding needs the case:write permission.`,
  stale: $localize`:@@catalog.mappings.dialog.stale:This identity is no longer in this list, so it may already be decided. Close to see the current list.`,
  alreadyDecided: $localize`:@@catalog.mappings.dialog.already-decided:This identity is bound to a case. A decided binding cannot be changed here.`,
  refusalTitle: $localize`:@@catalog.mappings.refusal.title:The decision was not taken`,
  unconfirmedTitle: $localize`:@@catalog.mappings.refusal.unconfirmed-title:The decision is not confirmed`,
  requestId: $localize`:@@catalog.mappings.refusal.request-id:Request ID`,
  boundNotice: $localize`:@@catalog.mappings.notice.bound:Identity bound to a case`,
  dismissedNotice: $localize`:@@catalog.mappings.notice.dismissed:Identity dismissed`,
  filterCases: $localize`:@@catalog.mappings.picker.filter:Filter loaded cases`,
  filterHint: $localize`:@@catalog.mappings.picker.filter-hint:Matches the name, stable ID or file path of the cases loaded so far.`,
  cases: $localize`:@@catalog.mappings.picker.cases:Test cases`,
  loadingCases: $localize`:@@catalog.mappings.picker.loading:Loading test cases…`,
  casesFailed: $localize`:@@catalog.mappings.picker.failed:Test cases could not be loaded`,
  retry: $localize`:@@catalog.mappings.picker.retry:Retry`,
  loadMore: $localize`:@@catalog.mappings.picker.load-more:Load more cases`,
  loadingMore: $localize`:@@catalog.mappings.picker.loading-more:Loading more cases…`,
  noCases: $localize`:@@catalog.mappings.picker.none:This project has no active or missing test case to bind to.`,
  noMatch: $localize`:@@catalog.mappings.picker.no-match:No loaded case matches.`,
  noMatchPartial: $localize`:@@catalog.mappings.picker.no-match-partial:No match among the loaded cases. Load more to search further.`,
  suggestedTag: $localize`:@@catalog.mappings.picker.suggested-tag:Suggested`,
  suggestedMissing: $localize`:@@catalog.mappings.picker.suggested-missing:The suggested case could not be read, so nothing is selected.`,
} as const;

export const STATE_LABELS: Readonly<Record<MappingState, string>> = {
  unmapped: $localize`:@@catalog.mappings.state.unmapped:Unmapped`,
  conflicted: $localize`:@@catalog.mappings.state.conflicted:Conflicted`,
  mapped: $localize`:@@catalog.mappings.state.mapped:Decided`,
};

export const EMPTY_STATES: Readonly<Record<MappingState, { title: string; description: string }>> =
  {
    unmapped: {
      title: $localize`:@@catalog.mappings.empty.unmapped-title:No unmapped identities`,
      description: $localize`:@@catalog.mappings.empty.unmapped:No imported identity is waiting for a first decision. This says nothing about test results.`,
    },
    conflicted: {
      title: $localize`:@@catalog.mappings.empty.conflicted-title:No conflicted identities`,
      description: $localize`:@@catalog.mappings.empty.conflicted:No imported identity has competing cases. This says nothing about test results.`,
    },
    mapped: {
      title: $localize`:@@catalog.mappings.empty.mapped-title:No decisions yet`,
      description: $localize`:@@catalog.mappings.empty.mapped:Identities appear here after someone binds or dismisses them.`,
    },
  };

/** A later page emptied by decisions says nothing about the pages before it. */
export const EMPTY_PAGE = {
  title: $localize`:@@catalog.mappings.empty.page-title:No identities on this page`,
  description: $localize`:@@catalog.mappings.empty.page:Nothing is left on this page. Go to the previous page to see the others.`,
} as const;

export const REFUSALS: Readonly<Record<MappingRefusal, string>> = {
  conflict: $localize`:@@catalog.mappings.refusal.conflict:This identity was already decided, or that case already stands for another identity. The list was read again.`,
  case_not_found: $localize`:@@catalog.mappings.refusal.case-not-found:That case is no longer a live case of this project. Choose another case. The list was read again.`,
  mapping_gone: $localize`:@@catalog.mappings.refusal.gone:This imported identity no longer exists. The list was read again.`,
  forbidden: $localize`:@@catalog.mappings.refusal.forbidden:You are not allowed to decide this mapping. Ask an administrator for the case:write permission.`,
  busy: $localize`:@@catalog.mappings.refusal.busy:The server is busy. Wait, then send the decision again.`,
  unconfirmed: $localize`:@@catalog.mappings.refusal.unconfirmed:The server did not confirm the decision, so it may or may not be recorded. Send it again: the same request is reused and cannot apply twice.`,
  other: $localize`:@@catalog.mappings.refusal.other:The server refused the change. Nothing was recorded.`,
};

export function stateLabel(row: CaseImportMappingDto): string {
  return row.dismissed ? MAPPING_COPY.dismissed : STATE_LABELS[row.state];
}

export function reviewName(name: string): string {
  return $localize`:@@catalog.mappings.row.review:Resolve ${name}:name:`;
}

export function viewName(name: string): string {
  return $localize`:@@catalog.mappings.row.view:View ${name}:name:`;
}

export function loadedCases(count: number, more: boolean): string {
  return more
    ? $localize`:@@catalog.mappings.picker.loaded-partial:Searching ${count}:count: loaded cases only; more are not loaded yet.`
    : $localize`:@@catalog.mappings.picker.loaded-all:Searching all ${count}:count: cases.`;
}

export function boundMessage(identity: string, caseName: string): string {
  return $localize`:@@catalog.mappings.notice.bound-detail:${identity}:identity: now stands for ${caseName}:caseName:.`;
}

export function dismissedMessage(identity: string): string {
  return $localize`:@@catalog.mappings.notice.dismissed-detail:${identity}:identity: stands for no test case.`;
}
