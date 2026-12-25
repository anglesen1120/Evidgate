// Presentation readings of the served release: no verdict is computed here.

import type { Params } from '@angular/router';

import type { StatusTone } from '../../../shared/ui/chips';
import type { ComponentView, ReleaseReason, ReleaseView } from '../data/release-model';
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

/** The components the evidence context lists: each one carries something its row alone does not. */
export function needsContext(component: ComponentView): boolean {
  return componentReasons(component).length > 0 || component.evaluation?.status === 'missing';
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
