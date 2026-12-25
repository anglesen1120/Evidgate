// The viewed step in the address (`?step=N`), so that a reload opens the step that was on screen.
// The address carries it only while it differs from the step the server's resources resume on: a
// plain address always means "resume". It names a step to show and never marks one as done.

import { DOCUMENT, LocationStrategy } from '@angular/common';
import { type Signal, computed, effect, inject, linkedSignal, untracked } from '@angular/core';

import { STEP_NUMBERS, type StepNumber } from '../data/step-derivation';

const STEP_PARAM = 'step';
/** Only lets a path-only address parse; it never leaves this module. */
const PARSE_BASE = 'http://address.invalid';

/** The step `url` asks for; `null` when it names none or something that is not a step. */
export function readStep(url: string): StepNumber | null {
  const asked = new URL(url, PARSE_BASE).searchParams.get(STEP_PARAM);
  return STEP_NUMBERS.find((step) => String(step) === asked) ?? null;
}

/**
 * The path, query and fragment of `url` asking for `step` (`null` asks for none), or `null` when
 * the address already says exactly that and must not be rewritten.
 */
export function withStep(url: string, step: StepNumber | null): string | null {
  const address = new URL(url, PARSE_BASE);
  const wanted = step === null ? null : String(step);
  if (address.searchParams.get(STEP_PARAM) === wanted) return null;
  if (wanted === null) address.searchParams.delete(STEP_PARAM);
  else address.searchParams.set(STEP_PARAM, wanted);
  return `${address.pathname}${address.search}${address.hash}`;
}

/**
 * Keeps the address in step with what is on screen, without a navigation: a router navigation here
 * would race the one a project create makes. `step` answers `undefined` to leave the address alone.
 * Returns the in-page ledger link, so that it keeps the wizard's route, query and step.
 * Must be called in an injection context.
 */
export function keepStepInAddress(
  step: () => StepNumber | null | undefined,
  currentUrl: Signal<string>,
): Signal<string> {
  const document = inject(DOCUMENT);
  const location = inject(LocationStrategy);
  const addressStep = linkedSignal<StepNumber | null | undefined, StepNumber | null>({
    source: step,
    computation: (wanted, previous) => (wanted === undefined ? (previous?.value ?? null) : wanted),
  });
  effect(() => {
    // A navigation drops the query, so it is written again.
    currentUrl();
    const wanted = step();
    if (wanted === undefined) return;
    untracked(() => {
      const history = document.defaultView?.history;
      const address = withStep(document.location.href, wanted);
      if (address !== null) history?.replaceState(history.state, '', address);
    });
  });
  return computed(() => {
    // `currentUrl` is the in-app address; the location strategy puts the locale base in front of
    // it, which is what makes the link resolve to this wizard rather than to the base route.
    const [path = ''] = currentUrl().split('#');
    const address = withStep(path, addressStep()) ?? path;
    return `${location.prepareExternalUrl(address)}#onboarding-resources`;
  });
}
