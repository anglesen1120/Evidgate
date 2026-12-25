// What the sample step says. Collection states say how much arrived, never whether tests passed.

import type { EvidenceRevision, RunStateDto } from '@evidgate/sdk';

/** A canceled run is never the sample run, so the step waits again instead of showing one. */
export type SampleStage = 'waiting' | Exclude<RunStateDto['state'], 'canceled'>;

export const SAMPLE_STAGE_TITLES: Readonly<Record<SampleStage, string>> = {
  waiting: $localize`:@@onboarding.sample.title-waiting:Waiting for the first run that was not canceled`,
  created: $localize`:@@onboarding.sample.title-created:Run created`,
  queued: $localize`:@@onboarding.sample.title-queued:Run queued`,
  running: $localize`:@@onboarding.sample.title-running:Tests are running`,
  collecting: $localize`:@@onboarding.sample.title-collecting:Collecting results`,
  complete: $localize`:@@onboarding.sample.title-complete:Collection complete`,
  incomplete: $localize`:@@onboarding.sample.title-incomplete:Collection incomplete`,
};

export const SAMPLE_STAGE_MESSAGES: Readonly<Record<SampleStage, string>> = {
  waiting: $localize`:@@onboarding.sample.message-waiting:This step does not start a run. Run your tests with the commands below, and the first run that was not canceled appears here.`,
  created: $localize`:@@onboarding.sample.message-created:Evidgate has the run but no results yet.`,
  queued: $localize`:@@onboarding.sample.message-queued:The run is waiting to start.`,
  running: $localize`:@@onboarding.sample.message-running:Results arrive as your tests report them. The decision stays pending until Evidgate gives one.`,
  collecting: $localize`:@@onboarding.sample.message-collecting:Evidgate is still collecting and checking what the run sent.`,
  complete: $localize`:@@onboarding.sample.message-complete:Evidgate finished collecting this run. That is not a test result: read the decision below, then choose Next.`,
  incomplete: $localize`:@@onboarding.sample.message-incomplete:Collection ended with something missing. The decision below says what Evidgate could evaluate. You can choose Next.`,
};

/** Said instead while a finished run has no decision, so nothing points at one. */
export const SAMPLE_PENDING_MESSAGES: Readonly<Partial<Record<SampleStage, string>>> = {
  complete: $localize`:@@onboarding.sample.message-complete-pending:Evidgate finished collecting this run. That is not a test result. You can choose Next without a decision.`,
  incomplete: $localize`:@@onboarding.sample.message-incomplete-pending:Collection ended with something missing. You can choose Next without a decision.`,
};

/** What a check the visitor asked for found, in the words the card already uses. */
export function checkedLabel(status: string): string {
  return $localize`:@@onboarding.sample.checked:Checked. ${status}:status:`;
}

export function frozenRevisionLabel(revision: EvidenceRevision, frozenAt: string): string {
  return $localize`:@@onboarding.sample.frozen-revision:Revision ${revision.revision_no}:revision: · frozen at ${frozenAt}:frozenAt: UTC`;
}

/** The wait a refused check served; nothing counts it down, the next check is held for it. */
export function retryWaitLabel(seconds: number): string {
  return $localize`:@@onboarding.sample.retry-wait:The server asked you to wait before checking again: ${seconds}:seconds: s.`;
}

export const SAMPLE_COPY = {
  evidenceRevision: $localize`:@@runs.evidence.revision-label:Evidence revision`,
  loading: $localize`:@@onboarding.sample.loading:Loading the sample run`,
  runId: $localize`:@@onboarding.sample.run-id:Sample run ID`,
  canceledTitle: $localize`:@@onboarding.sample.title-canceled:Run canceled`,
  canceledNote: $localize`:@@onboarding.sample.message-canceled:A canceled run does not complete this step. Run your tests again: this step follows the first run that was not canceled. You can also choose Skip for now to continue setup.`,
  openRun: $localize`:@@onboarding.sample.open-run:Open this run`,
  openRuns: $localize`:@@onboarding.sample.open-runs:Open Runs`,
  checking: $localize`:@@onboarding.sample.checking:This page checks by itself while it is open.`,
  stopped: $localize`:@@onboarding.sample.stopped:This page stopped checking by itself.`,
  noDecisionYet: $localize`:@@onboarding.sample.no-decision:There is no decision yet and this page no longer checks by itself.`,
  checkNow: $localize`:@@onboarding.sample.check-now:Check now`,
  checkingNow: $localize`:@@onboarding.sample.checking-now:Checking…`,
  checkedNoDecision: $localize`:@@onboarding.sample.checked-no-decision:Checked. There is still no decision.`,
  pollFailed: $localize`:@@onboarding.sample.poll-failed:The run could not be checked. The last answer is still shown.`,
  requestId: $localize`:@@onboarding.sample.request-id:Request ID`,
  rateLimited: $localize`:@@shared.retry-after.title:429 · Rate limited`,
  retryWaitUnknown: $localize`:@@shared.retry-after.interval-unavailable: The server did not say how long to wait `,
  moreAttempts: $localize`:@@onboarding.sample.more-attempts:Only the first attempts are shown here. Open the run to see all of them.`,
  moreAttemptsOnly: $localize`:@@onboarding.sample.more-attempts-only:Only the first attempts are shown here.`,
  commandsTitle: $localize`:@@onboarding.sample.commands-title:Run your tests from your machine`,
  commandsHint: $localize`:@@onboarding.sample.commands-hint:Replace the placeholders, then run these commands next to your Playwright config. They contain no credentials.`,
  commandsCopy: $localize`:@@onboarding.sample.commands-copy:Copy run commands`,
  commandsCopied: $localize`:@@onboarding.sample.commands-copied:Run commands copied.`,
  commandsFailed: $localize`:@@onboarding.sample.commands-failed:Copy was unavailable. Select the commands above and copy them manually.`,
  needsTitle: $localize`:@@onboarding.sample.needs-title:Before you run`,
  needsRuntime: $localize`:@@onboarding.sample.needs-runtime:Node.js 22 or newer and @playwright/test 1.63.0 or newer next to your Playwright config.`,
  needsInstall: $localize`:@@onboarding.sample.needs-install:The Evidgate CLI and reporter are not published to a package registry yet. Build an Evidgate checkout with npm ci && npm run build, then link the reporter with npm link <checkout>/packages/adapter-playwright.`,
  needsCaseIds: $localize`:@@onboarding.sample.needs-case-ids:Every selected test carries its case's stable identity, not its case ID, in an evidgate.id annotation.`,
  needsToken: $localize`:@@onboarding.sample.needs-token:An ingest token of this project, created in step 2 under "Send results from your CI".`,
  needsRevisions: $localize`:@@onboarding.sample.needs-revisions:The suite revision ID and environment revision ID you test: ask whoever set up the suite and test environment.`,
  needsRevisionsSuite: $localize`:@@onboarding.sample.needs-revisions-suite:A suite composition page address ends with the suite revision ID.`,
} as const;
