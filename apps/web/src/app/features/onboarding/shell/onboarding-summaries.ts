import { REQUIRED_STEPS, type StepNumber } from '../data/step-derivation';

/** One navigator step: the number the store derives with, and its visible label. */
export interface OnboardingStep {
  readonly number: StepNumber;
  readonly label: string;
}

/** The five documented steps of the wizard, in order (plan 09.2.1 §10 T1, decision (c)). */
export const ONBOARDING_STEPS: readonly OnboardingStep[] = [
  { number: 1, label: $localize`:@@onboarding.step.project:Create project` },
  { number: 2, label: $localize`:@@onboarding.step.source:Tracker or documents` },
  { number: 3, label: $localize`:@@onboarding.step.sample:Sample run` },
  { number: 4, label: $localize`:@@onboarding.step.compare:Compare reports` },
  { number: 5, label: $localize`:@@onboarding.step.enable:Enable collection` },
];

/** The icon each step's status renders; the text beside it carries the same meaning. */
export const ONBOARDING_STEP_ICONS = {
  complete: 'lucideCircleCheck',
  required: 'lucideClock',
  upcoming: 'lucideCircle',
} as const;

/** How many of the required steps the server-confirmed derivation marks done. */
export function completedStepCount(done: Readonly<Record<StepNumber, boolean>>): number {
  let completed = 0;
  for (const step of REQUIRED_STEPS) if (done[step]) completed += 1;
  return completed;
}

/** The completion count in words, for the card header and the bar's value text. */
export function completionSummary(completed: number, total: number): string {
  return $localize`:@@onboarding.shell.progress-count:${completed}:COMPLETED: of ${total}:TOTAL: steps complete`;
}

/** The step the visitor is looking at, with its position. Its own sentence, so it is punctuated. */
export function viewedSummary(steps: readonly OnboardingStep[], viewed: StepNumber): string {
  const total = steps.length;
  const label = steps[viewed - 1]?.label ?? '';
  return $localize`:@@onboarding.shell.viewed-summary:Viewing ${viewed}:NUMBER: of ${total}:TOTAL:: ${label}:LABEL:`;
}

/**
 * The step the server-confirmed derivation says is next, or the terminal sentence. A sentence
 * of its own: it closes with a period, so it never reads as one phrase with the project context
 * that follows it.
 */
export function nextSummary(
  steps: readonly OnboardingStep[],
  current: StepNumber | 'enabled',
  completed: number,
): string {
  const total = steps.length;
  if (current === 'enabled') {
    const required = REQUIRED_STEPS.length;
    // Collection can be enabled with steps skipped; only a full count is "all complete".
    return completed === required
      ? $localize`:@@onboarding.shell.all-complete:All ${required}:TOTAL: steps complete.`
      : $localize`:@@onboarding.shell.collection-enabled:Evidence collection is enabled.`;
  }
  const label = steps[current - 1]?.label ?? '';
  return $localize`:@@onboarding.shell.next-summary:Next required ${current}:NUMBER: of ${total}:TOTAL:: ${label}:LABEL:.`;
}
