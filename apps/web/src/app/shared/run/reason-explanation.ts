import { MISSING_CODES, type MissingCode } from './decision-view-model';

/** The diagnostic code remains visible beside this explanation on both evidence surfaces. */
export function missingReasonExplanation(code: MissingCode): string {
  switch (code) {
    case 'missing_shard':
      return $localize`:@@shared.run.evidence.reason.missing-shard:Shard evidence is missing.`;
    case 'count_mismatch':
      return $localize`:@@shared.run.evidence.reason.count-mismatch:Collected and expected counts do not match.`;
    case 'artifact_missing':
      return $localize`:@@shared.run.evidence.reason.artifact-missing:A required artifact is missing.`;
    case 'build_mismatch':
      return $localize`:@@shared.run.evidence.reason.build-mismatch:The reported build does not match the manifest.`;
    case 'unknown_status':
      return $localize`:@@shared.run.evidence.reason.unknown-status:A reported result status is not recognized.`;
    case 'setup_error':
      return $localize`:@@shared.run.evidence.reason.setup-error:Test setup reported an error.`;
    case 'stale_epoch':
      return $localize`:@@shared.run.evidence.reason.stale-epoch:Evidence belongs to a stale producer epoch.`;
    case 'missing_result':
      return $localize`:@@shared.run.evidence.reason.missing-result:An expected test result is missing.`;
    case 'shard_timeout':
      return $localize`:@@shared.run.evidence.reason.shard-timeout:A shard was stopped at the shard time limit before its tests finished, so its results may be incomplete. Check why the shard hangs, or raise the limit and run again.`;
  }
}

export function decisionReasonExplanation(code: string): string | null {
  const missing = MISSING_CODES.find((known) => known === code);
  if (missing !== undefined) return missingReasonExplanation(missing);
  switch (code) {
    case 'scope_build_policy_pinned':
      return $localize`:@@shared.run.decision.reason.scope-build-policy-pinned:The pinned scope, build and policy passed evaluation.`;
    case 'required_assertion_failed':
      return $localize`:@@shared.run.decision.reason.required-assertion-failed:A required assertion failed.`;
    case 'stale_epoch_only':
      return $localize`:@@shared.run.decision.reason.stale-epoch-only:Only evidence from stale producer epochs was received.`;
    case 'expected_count_zero':
      return $localize`:@@shared.run.decision.reason.expected-count-zero:The required scope expects no tests, and the policy does not allow an empty suite.`;
    case 'empty_suite_allowed':
      return $localize`:@@shared.run.decision.reason.empty-suite-allowed:The suite is empty, as permitted by the policy.`;
    case 'critical_not_executed':
      return $localize`:@@shared.run.decision.reason.critical-not-executed:A test required by the policy was skipped or blocked.`;
    case 'unknown_required_artifact_kind':
      return $localize`:@@shared.run.decision.reason.unknown-required-artifact-kind:The policy requires an unrecognized artifact kind.`;
    case 'flaky_budget_exceeded':
      return $localize`:@@shared.run.decision.reason.flaky-budget-exceeded:Non-critical retry changes exceeded the policy's flaky-test budget.`;
    case 'advisory_only_run':
      return $localize`:@@shared.run.decision.reason.advisory-only-run:This fork run is advisory only and cannot produce a passing decision.`;
    case 'subset_rerun':
      return $localize`:@@shared.run.decision.reason.subset-rerun:This rerun re-executed only part of the plan and cannot produce a passing decision.`;
    case 'suite_not_covered':
      return $localize`:@@shared.run.decision.reason.suite-not-covered:This run did not plan every case and variant its suite requires, and the policy demands the whole suite, so it cannot produce a passing decision. Run the whole suite.`;
    default:
      return null;
  }
}
