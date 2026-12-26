// Presentation readings of the served release: no verdict is computed here.

import type { Params } from '@angular/router';

import { rfc3339InstantMs } from '../../../shared/time/rfc3339-instant';
import type { StatusTone } from '../../../shared/ui/chips';
import type {
  ComponentView,
  EvidenceState,
  ReleaseReason,
  ReleaseView,
} from '../data/release-model';
import { REASON_COPY, RELEASE_COPY } from './release-view-copy';

/** What the decision read lets the screen say: `hidden` is a refused read, not an absent decision. */
export type DecisionAvailability = 'ready' | 'loading' | 'hidden' | 'unavailable';

/** An unknown code keeps a plain sentence; the code itself is always shown beside it. */
export function reasonText(code: ReleaseReason): string {
  return (
    (REASON_COPY as Readonly<Record<string, string | undefined>>)[code] ??
    RELEASE_COPY.unknownReason
  );
}

export interface ReasonLine {
  readonly code: ReleaseReason | null;
  readonly text: string;
}

/**
 * The reasons one component shows. A component that records only a label is always reported as
 * unbound by the server, so that code is replaced by the reason that actually applies to it.
 */
export function componentReasons(component: ComponentView): readonly ReasonLine[] {
  if (component.evaluation?.status === 'manual') return [];
  const served = component.evaluation?.reasons ?? [];
  const lines: ReasonLine[] = component.labelOnly
    ? [{ code: null, text: RELEASE_COPY.labelOnlyReason }]
    : [];
  for (const code of served) {
    if (component.labelOnly && code === 'component_run_unbound') continue;
    lines.push({ code, text: reasonText(code) });
  }
  return lines;
}

export interface StatusWord {
  readonly label: string;
  readonly tone: StatusTone;
}

/** Null while the decision says nothing about this component. */
export function componentStatus(component: ComponentView): StatusWord | null {
  const evaluation = component.evaluation;
  if (evaluation?.status === 'evaluated') return { label: RELEASE_COPY.evaluated, tone: 'neutral' };
  if (evaluation?.status === 'manual') return { label: RELEASE_COPY.manualOnly, tone: 'neutral' };
  if (component.labelOnly) return { label: RELEASE_COPY.noBuild, tone: 'neutral' };
  return evaluation === null ? null : { label: RELEASE_COPY.missing, tone: 'warning' };
}

export const EVIDENCE_STATE_WORDS: Readonly<Record<EvidenceState, StatusWord>> = {
  current: { label: RELEASE_COPY.evidenceCurrent, tone: 'neutral' },
  newer_evidence: { label: RELEASE_COPY.evidenceNewer, tone: 'warning' },
  not_evaluated: { label: RELEASE_COPY.evidenceNotEvaluated, tone: 'warning' },
  run_canceled: { label: RELEASE_COPY.evidenceCanceled, tone: 'warning' },
  predates_build: { label: RELEASE_COPY.evidencePredates, tone: 'warning' },
  no_run: { label: RELEASE_COPY.evidenceNoRun, tone: 'warning' },
  unknown: { label: RELEASE_COPY.evidenceUnknown, tone: 'warning' },
};

/** Why the component's evidence is not current; null when it is, or when nothing was judged. */
export function staleState(component: ComponentView): Exclude<EvidenceState, 'current'> | null {
  const evaluation = component.evaluation;
  return evaluation === null ||
    evaluation.status === 'manual' ||
    evaluation.evidenceState === 'current'
    ? null
    : evaluation.evidenceState;
}

/** The evidence context sentence; a component with no run is already explained by its reason. */
export function freshnessSentence(component: ComponentView): string | null {
  switch (staleState(component)) {
    case 'newer_evidence':
      return component.evaluation?.status === 'evaluated'
        ? RELEASE_COPY.newerText
        : RELEASE_COPY.newerUnusedText;
    case 'not_evaluated':
      return component.evaluation?.status === 'evaluated'
        ? RELEASE_COPY.notEvaluatedText
        : RELEASE_COPY.notEvaluatedUnusedText;
    case 'run_canceled':
      return RELEASE_COPY.canceledText;
    case 'predates_build':
      return RELEASE_COPY.predatesText;
    default:
      return null;
  }
}

/** The earliest or latest of the served instants, as served; null when none was served. */
function edgeInstant(values: readonly (string | null)[], pick: 'earliest' | 'latest') {
  let edge: { readonly raw: string; readonly ms: number } | null = null;
  for (const raw of values) {
    const ms = raw === null ? null : rfc3339InstantMs(raw);
    if (raw === null || ms === null) continue;
    if (edge === null || (pick === 'earliest' ? ms < edge.ms : ms > edge.ms)) edge = { raw, ms };
  }
  return edge;
}

/** The oldest evidence the decision used. */
export function oldestEvidence(components: readonly ComponentView[]) {
  return edgeInstant(
    components.map((c) => c.evaluation?.evidenceAt ?? null),
    'earliest',
  );
}

/** The last open late-results window; the server alone says whether one is open. */
export function latestLateUntil(components: readonly ComponentView[]): string | null {
  const values = components.map((c) => c.evaluation?.lateUntil ?? null);
  return edgeInstant(values, 'latest')?.raw ?? null;
}

const MINUTE_MS = 60_000;
const HOUR_MS = 60 * MINUTE_MS;
const DAY_MS = 24 * HOUR_MS;

/** How long ago, in the largest unit that stays informative. An age, never a limit. */
export function ageText(fromMs: number, nowMs: number, locale: string): string {
  const elapsed = Math.max(0, nowMs - fromMs);
  const [unit, size] =
    elapsed >= 2 * DAY_MS
      ? (['day', DAY_MS] as const)
      : elapsed >= HOUR_MS
        ? (['hour', HOUR_MS] as const)
        : (['minute', MINUTE_MS] as const);
  const format = new Intl.RelativeTimeFormat(locale, { numeric: 'always' });
  return format.format(-Math.floor(elapsed / size), unit);
}

/** The components the evidence context lists: each one carries something its row alone does not. */
export function needsContext(component: ComponentView): boolean {
  return (
    componentReasons(component).length > 0 ||
    component.evaluation?.status === 'missing' ||
    staleState(component) !== null
  );
}

/** False when the evidence context would hold nothing but its empty sentence. */
export function hasContext(view: ReleaseView): boolean {
  return view.components.some(needsContext) || (view.decision?.manualInputs.length ?? 0) > 0;
}

/** The counted run opens on the revision the decision counted, not on whatever is newest. */
export function runQuery(component: ComponentView, runId: string): Params | null {
  const evaluation = component.evaluation;
  return evaluation?.runId === runId && evaluation.evidenceRevision !== null
    ? { evidence_revision: evaluation.evidenceRevision }
    : null;
}

/** The last characters of an identifier: time-ordered ids share their first ones. */
export function shortId(id: string): string {
  return id.slice(-8);
}
