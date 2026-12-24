import { escapeFormatChars } from '../ui/values/ref-name-display';

export const RUN_DETAIL_NOT_PROVIDED = $localize`:@@shared.run.not-provided:Not provided`;

export type RunValueKind = 'purpose' | 'attempt' | 'identity' | 'producer' | 'decision' | 'mode';

/** Only application-owned enum values are translated; caller-written identifiers stay verbatim. */
export function runValueLabel(kind: RunValueKind, value: string): string {
  switch (`${kind}:${value}`) {
    case 'purpose:regular':
      return $localize`:@@shared.run.value.purpose-regular:Regular run`;
    case 'purpose:replay':
      return $localize`:@@shared.run.value.purpose-replay:Replay`;
    case 'attempt:passed':
      return $localize`:@@shared.run.value.status-passed:Passed`;
    case 'attempt:failed':
      return $localize`:@@shared.run.value.status-failed:Failed`;
    case 'attempt:skipped':
      return $localize`:@@shared.run.value.status-skipped:Skipped`;
    case 'attempt:timed_out':
      return $localize`:@@shared.run.value.status-timed-out:Timed out`;
    case 'attempt:error':
      return $localize`:@@shared.run.value.status-error:Error`;
    case 'attempt:blocked':
      return $localize`:@@shared.run.value.status-blocked:Blocked`;
    case 'identity:bound':
      return $localize`:@@shared.run.value.identity-bound:Bound`;
    case 'identity:unbound':
      return $localize`:@@shared.run.value.identity-unbound:Unbound`;
    case 'producer:open':
      return $localize`:@@shared.run.value.producer-open:Open`;
    case 'producer:finalized':
      return $localize`:@@shared.run.value.producer-finalized:Finalized`;
    case 'decision:evaluated':
      return $localize`:@@shared.run.value.decision-evaluated:Evaluated`;
    case 'decision:pending':
      return $localize`:@@shared.run.value.decision-pending:Not evaluated`;
    case 'decision:unavailable':
      return $localize`:@@shared.run.value.decision-unavailable:Unavailable`;
    case 'mode:live':
      return $localize`:@@shared.run.value.decision-live:Live evaluation`;
    default:
      return escapeFormatChars(value);
  }
}
