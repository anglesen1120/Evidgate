import { FormControl, FormGroup, Validators, type ValidatorFn } from '@angular/forms';
import { type RequirementDraft, REQUIREMENT_KINDS } from './requirements.model';

export const REQUIREMENT_BODY_LIMIT = 20_000;

// Counted in NFC code points so an astral character or a decomposed accent is
// one unit to the author, matching what the server stores.
export function requirementBodyCount(body: string): number {
  return [...body.normalize('NFC')].length;
}

const bodyLimit: ValidatorFn = (control) =>
  requirementBodyCount(String(control.value ?? '')) > REQUIREMENT_BODY_LIMIT
    ? { bodyLimit: true }
    : null;
// `Validators.required` is a method reference this config reads as an unbound method.
const required: ValidatorFn = (control) => (control.value === null ? { required: true } : null);
const nonblank: ValidatorFn = (control) =>
  String(control.value ?? '').trim() ? null : { required: true };
const knownKind: ValidatorFn = (control) => {
  const value: unknown = control.value;
  return REQUIREMENT_KINDS.some((kind) => kind === value) ? null : { knownKind: true };
};

export function createRequirementForm(draft: RequirementDraft) {
  return new FormGroup({
    kind: new FormControl(draft.kind, {
      nonNullable: true,
      validators: [required, knownKind],
    }),
    title: new FormControl(draft.title, { nonNullable: true, validators: [nonblank] }),
    parent_requirement_id: new FormControl(draft.parent_requirement_id ?? '', {
      nonNullable: true,
    }),
    feature_node_id: new FormControl(draft.feature_node_id ?? '', { nonNullable: true }),
    external_ref: new FormControl(draft.external_ref ?? '', {
      nonNullable: true,
      validators: [Validators.pattern(/^[A-Za-z0-9._:/#-]{1,128}$/)],
    }),
    body: new FormControl(draft.body, { nonNullable: true, validators: [bodyLimit] }),
    reason: new FormControl(draft.reason, { nonNullable: true }),
  });
}

export type RequirementForm = ReturnType<typeof createRequirementForm>;

export function draftFromForm(form: RequirementForm): RequirementDraft {
  const value = form.getRawValue();
  return {
    ...value,
    parent_requirement_id: value.parent_requirement_id || null,
    feature_node_id: value.feature_node_id || null,
    external_ref: value.external_ref || null,
  };
}

export function formValueFromDraft(draft: RequirementDraft) {
  return {
    kind: draft.kind,
    title: draft.title,
    parent_requirement_id: draft.parent_requirement_id ?? '',
    feature_node_id: draft.feature_node_id ?? '',
    external_ref: draft.external_ref ?? '',
    body: draft.body,
    reason: draft.reason,
  };
}
