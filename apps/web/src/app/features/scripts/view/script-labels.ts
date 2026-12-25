// Every served code of the generated-scripts API in words and a tone. Each map is typed by the
// SDK union, so a code added by the server stops the build here instead of showing up untranslated.
import type { ErrorEnvelopeDetail } from '@evidgate/sdk';

import type { StatusTone } from '../../../shared/ui/chips';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type { ScriptAction } from '../data/script-detail.store';
import type { ScriptDetail, ScriptListItem, ScriptRetireReason } from '../data/script-model';

export interface Badge {
  readonly tone: StatusTone;
  readonly label: string;
}

type ScriptState = ScriptListItem['state'];
type RevisionState = ScriptListItem['revision_state'];
type LintState = ScriptListItem['lint_state'];
type Signal = ScriptListItem['stability']['signal'];
type Step = ScriptDetail['steps'][number];
type BindingState = Step['binding_state'];
type StepReason = NonNullable<Step['reason']>;
type LocatorStrategy = NonNullable<Step['locator']>['strategy'];
type Run = ScriptDetail['stability']['runs'][number];
type RunOutcome = Run['outcome'];
type ExclusionReason = NonNullable<Run['reason']>;
type RunOrigin = Run['run_origin'];

export const STATE_BADGES: Readonly<Record<ScriptState, Badge>> = {
  draft: { tone: 'neutral', label: $localize`:@@scripts.state.draft:Draft` },
  active: { tone: 'success', label: $localize`:@@scripts.state.active:Active` },
  flaky: { tone: 'warning', label: $localize`:@@scripts.state.flaky:Flaky` },
  retired: { tone: 'neutral', label: $localize`:@@scripts.state.retired:Retired` },
};

export const REVISION_BADGES: Readonly<Record<RevisionState, Badge>> = {
  none: { tone: 'neutral', label: $localize`:@@scripts.revision.none:Not approved` },
  approved: { tone: 'info', label: $localize`:@@scripts.revision.approved:Approved` },
};

export const LINT_BADGES: Readonly<Record<LintState, Badge>> = {
  passed: { tone: 'success', label: $localize`:@@scripts.lint.passed:Lint passed` },
  failed: { tone: 'danger', label: $localize`:@@scripts.lint.failed:Lint rejected` },
  unavailable: { tone: 'warning', label: $localize`:@@scripts.lint.unavailable:Lint unavailable` },
};

export const SIGNAL_BADGES: Readonly<Record<Signal, Badge>> = {
  stable: { tone: 'success', label: $localize`:@@scripts.signal.stable:Stable` },
  unstable: { tone: 'warning', label: $localize`:@@scripts.signal.unstable:Unstable` },
  insufficient: {
    tone: 'neutral',
    label: $localize`:@@scripts.signal.insufficient:Not enough runs`,
  },
  no_evidence: { tone: 'neutral', label: $localize`:@@scripts.signal.no-evidence:No evidence` },
};

export const SIGNAL_HELP: Readonly<Record<Signal, string>> = {
  stable: $localize`:@@scripts.signal-help.stable:The last three counted runs on the newest build were green on the first attempt. A flaky script can read this until three green runs finished after its failure.`,
  unstable: $localize`:@@scripts.signal-help.unstable:A counted run on the newest build needed a retry or failed.`,
  insufficient: $localize`:@@scripts.signal-help.insufficient:Fewer than three runs are counted on the newest build.`,
  no_evidence: $localize`:@@scripts.signal-help.no-evidence:No run is counted for this script yet.`,
};

export const BINDING_BADGES: Readonly<Record<BindingState, Badge>> = {
  bound: { tone: 'success', label: $localize`:@@scripts.binding.bound:Bound` },
  unbound: { tone: 'warning', label: $localize`:@@scripts.binding.unbound:Unbound` },
  not_applicable: {
    tone: 'neutral',
    label: $localize`:@@scripts.binding.not-applicable:Not applicable`,
  },
};

export const STEP_REASONS: Readonly<Record<StepReason, string>> = {
  navigation_only: $localize`:@@scripts.step-reason.navigation-only:The step only navigates`,
  data_setup: $localize`:@@scripts.step-reason.data-setup:The step only sets up data`,
  assertion_on_absence: $localize`:@@scripts.step-reason.assertion-on-absence:The step checks that something is absent`,
  ambiguous_match: $localize`:@@scripts.step-reason.ambiguous-match:Several elements matched`,
  no_candidate: $localize`:@@scripts.step-reason.no-candidate:No element matched`,
  element_not_reached: $localize`:@@scripts.step-reason.element-not-reached:The element was never reached`,
  origin_refused: $localize`:@@scripts.step-reason.origin-refused:The page was outside the allowed origins`,
  model_unmapped: $localize`:@@scripts.step-reason.model-unmapped:The model mapped no element to this step`,
  pre_check_failed: $localize`:@@scripts.step-reason.pre-check-failed:The check before the action failed`,
  capture_unavailable: $localize`:@@scripts.step-reason.capture-unavailable:The page could not be captured`,
};

export const STEP_SOURCES: Readonly<Record<Step['source'], string>> = {
  rules: $localize`:@@scripts.step-source.rules:Locator rules`,
  none: $localize`:@@scripts.step-source.none:No locator source`,
};

export const LOCATOR_STRATEGIES: Readonly<Record<LocatorStrategy, string>> = {
  role: $localize`:@@scripts.locator.role:Role`,
  label: $localize`:@@scripts.locator.label:Label`,
  testid: $localize`:@@scripts.locator.testid:Test id`,
  text: $localize`:@@scripts.locator.text:Text`,
  css: $localize`:@@scripts.locator.css:CSS`,
};

export const OUTCOME_BADGES: Readonly<Record<RunOutcome, Badge>> = {
  green: { tone: 'success', label: $localize`:@@scripts.outcome.green:Green` },
  retry_green: {
    tone: 'warning',
    label: $localize`:@@scripts.outcome.retry-green:Green after retry`,
  },
  red: { tone: 'danger', label: $localize`:@@scripts.outcome.red:Red` },
  excluded: { tone: 'neutral', label: $localize`:@@scripts.outcome.excluded:Not counted` },
};

export const EXCLUSION_REASONS: Readonly<Record<ExclusionReason, string>> = {
  script_retired: $localize`:@@scripts.excluded.script-retired:The script was retired`,
  origin_not_ci: $localize`:@@scripts.excluded.origin-not-ci:The run did not come from CI`,
  fork_run: $localize`:@@scripts.excluded.fork-run:The run came from a fork`,
  hash_mismatch: $localize`:@@scripts.excluded.hash-mismatch:The run used different script text`,
  no_linked_case: $localize`:@@scripts.excluded.no-linked-case:No test case is linked`,
  case_not_run: $localize`:@@scripts.excluded.case-not-run:The linked case did not run`,
  build_incomplete: $localize`:@@scripts.excluded.build-incomplete:The build identity is incomplete`,
  before_approval: $localize`:@@scripts.excluded.before-approval:The run finished before approval`,
};

export const RUN_ORIGINS: Readonly<Record<RunOrigin, string>> = {
  ci: $localize`:@@scripts.origin.ci:CI`,
  local: $localize`:@@scripts.origin.local:Local`,
  hosted: $localize`:@@scripts.origin.hosted:Hosted by Evidgate`,
  unknown: $localize`:@@scripts.origin.unknown:Unknown`,
};

export const RETIRE_REASONS: Readonly<Record<ScriptRetireReason, string>> = {
  superseded: $localize`:@@scripts.retire-reason.superseded:Superseded`,
  obsolete_case: $localize`:@@scripts.retire-reason.obsolete-case:The manual case is obsolete`,
  replaced_by_new_generation: $localize`:@@scripts.retire-reason.replaced:Replaced by a new generation`,
  withdrawn: $localize`:@@scripts.retire-reason.withdrawn:Withdrawn`,
};

export const ACTION_LABELS: Readonly<Record<ScriptAction, string>> = {
  approve: $localize`:@@scripts.action.approve:Approve`,
  check: $localize`:@@scripts.action.check:Check stability`,
  activate: $localize`:@@scripts.action.activate:Activate`,
  retire: $localize`:@@scripts.action.retire:Retire`,
};

const REFUSAL_REASONS: ReadonlyMap<string, string> = new Map([
  ['script_retired', $localize`:@@scripts.refusal.script-retired:The script is retired.`],
  ['unbound_steps', $localize`:@@scripts.refusal.unbound-steps:A step has no locator.`],
  ['lint_failed', $localize`:@@scripts.refusal.lint-failed:The locator lint rejected the script.`],
  [
    'case_not_approved',
    $localize`:@@scripts.refusal.case-not-approved:The manual case version is not approved.`,
  ],
  [
    'approval_missing',
    $localize`:@@scripts.refusal.approval-missing:There is no approved revision.`,
  ],
  ['no_counted_runs', $localize`:@@scripts.refusal.no-counted-runs:No run is counted yet.`],
  [
    'green_runs_missing',
    $localize`:@@scripts.refusal.green-runs-missing:Not enough green first-attempt runs on one build.`,
  ],
  [
    'hash_mismatch',
    $localize`:@@scripts.refusal.hash-mismatch:The stored source is no longer the text you read.`,
  ],
]);

/** One sentence per refusal detail; a reason this build does not know is shown as sent. */
export function refusalSentence(detail: ErrorEnvelopeDetail): string | null {
  const reason = detail.reason;
  if (!reason) return null;
  const sentence = REFUSAL_REASONS.get(reason) ?? escapeFormatChars(reason);
  return detail.limit === undefined || detail.actual === undefined
    ? sentence
    : $localize`:@@scripts.refusal.counts:${sentence}:sentence: Needed: ${detail.limit}:limit:, found: ${detail.actual}:actual:.`;
}
