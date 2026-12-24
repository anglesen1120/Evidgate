// Turns the create store's typed problems into the words the form shows.
import type {
  CreateFailure,
  CreateRefusalPlace,
  FieldError,
  SelectionProblem,
} from './manual-run-create.model';
import {
  MANUAL_RUN_CREATE_COPY as copy,
  MANUAL_RUN_REFERENCE_COPY,
  manualRunLimit,
  manualRunTooLong,
} from './manual-runs.copy';

/** `selected` is the number of chosen ids in the active mode. */
export function selectionWords(problem: SelectionProblem | null, selected: number): string | null {
  switch (problem?.kind) {
    case undefined:
      return null;
    case 'node-required':
      return copy.needNode;
    case 'requirements-range':
      return selected === 0 ? copy.needRequirements : manualRunLimit(problem.max);
    case 'cases-range':
      return selected === 0 ? copy.needCases : manualRunLimit(problem.max);
    case 'case-limit':
      return manualRunLimit(problem.max);
  }
}

export function textFieldWords(
  problem: FieldError | undefined,
  missing: string,
  max: number,
): string | null {
  switch (problem) {
    case undefined:
      return null;
    case 'required':
      return missing;
    case 'too-long':
      return manualRunTooLong(max);
    case 'format':
      return MANUAL_RUN_REFERENCE_COPY.invalid;
    case 'invalid':
      return copy.invalidValue;
  }
}

/** The server's refusal of one place of the form; `null` when it refused something else. */
export function refusedAt(failure: CreateFailure | null, place: CreateRefusalPlace): string | null {
  if (failure?.kind !== 'refused' || failure.place !== place) return null;
  if (place === 'release' && failure.error.code === 'release_not_active') {
    return copy.releaseNotActive;
  }
  return place === 'selection' ? copy.emptyOrLarge : null;
}
