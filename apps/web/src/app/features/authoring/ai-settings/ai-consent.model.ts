import type { HealingOptInView } from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';

export const CONSENT_READ = 'healing:triage';
export const CONSENT_CONFIGURE = 'healing:configure';

/** What the server says about the provider this installation is configured with. */
export interface ConsentReading {
  readonly provider: string | null;
  readonly soleConsentAvailable: boolean;
  /** The newest row naming `provider`; a row for another destination consents to nothing here. */
  readonly latest: HealingOptInView | null;
}

type EndedState = Exclude<HealingOptInView['state'], 'requested' | 'active'>;

export type ConsentView =
  | { readonly kind: 'restricted' | 'loading' | 'error' | 'unconfigured' }
  | {
      /** `offer`: this member may consent alone. `manual`: two administrators must. */
      readonly kind: 'offer' | 'manual';
      readonly provider: string;
      readonly pending: HealingOptInView | null;
      readonly ended: EndedState | null;
    }
  | { readonly kind: 'active'; readonly provider: string; readonly row: HealingOptInView };

export interface ConsentFailure {
  readonly error: ApiError;
  /** The request is stored and only its approval failed. */
  readonly requestSaved: boolean;
}

/** `null` means every project; otherwise the projects the row is limited to. */
export function consentedProjects(scope: HealingOptInView['scope']): readonly unknown[] | null {
  if (scope['all'] === true) return null;
  const projects = scope['projects'];
  return Array.isArray(projects) ? (projects as readonly unknown[]) : [];
}

export function consentFailureText(failure: ConsentFailure): string {
  if (failure.requestSaved) {
    return $localize`:@@authoring.ai-consent.error-saved:Your request is saved, but AI is not on yet.`;
  }
  switch (failure.error.kind) {
    case 'forbidden':
      return $localize`:@@authoring.ai-consent.error-forbidden:The server refused this. Your permission or the member list may have changed.`;
    case 'conflict':
    case 'idempotency_conflict':
    case 'not_found':
      return $localize`:@@authoring.ai-consent.error-changed:The consent changed meanwhile. Check the current status.`;
    case 'network':
    case 'timeout':
      return $localize`:@@authoring.ai-consent.error-unknown:No answer from the server. Check the current status, then try again.`;
    default:
      return $localize`:@@authoring.ai-consent.error-failed:The change was not made. Try again.`;
  }
}
