import type { ValidationErrors, ValidatorFn } from '@angular/forms';
import {
  requirementBodyCount,
  type RequirementField,
  type RequirementForm,
} from './requirement-form';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

const TITLE_LIMIT = 200;
const REASON_LIMIT = 500;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const textLimit =
  (limit: number): ValidatorFn =>
  (control) =>
    requirementBodyCount(String(control.value ?? '')) > limit ? { textLimit: limit } : null;

const identifier: ValidatorFn = (control) => {
  const value = String(control.value ?? '');
  return value === '' || UUID.test(value) ? null : { identifier: true };
};

/** The contract's length and ID limits, so the author hears of them before the server does. */
export function addContractLimits(form: RequirementForm): void {
  const { title, reason, parent_requirement_id, feature_node_id } = form.controls;
  title.addValidators(textLimit(TITLE_LIMIT));
  reason.addValidators(textLimit(REASON_LIMIT));
  parent_requirement_id.addValidators(identifier);
  feature_node_id.addValidators(identifier);
  for (const control of [title, reason, parent_requirement_id, feature_node_id]) {
    control.updateValueAndValidity({ emitEvent: false });
  }
}

function clientMessage(errors: ValidationErrors): string | null {
  if (errors['required']) return copy.errorRequired;
  if (errors['knownKind']) return copy.errorKind;
  if (errors['pattern']) return copy.errorReference;
  if (errors['bodyLimit']) return copy.errorBodyLimit;
  if (errors['identifier']) return copy.errorId;
  if (typeof errors['textLimit'] === 'number') return copy.errorTextLimit(errors['textLimit']);
  return null;
}

function serverMessage(field: RequirementField, reason: string): string {
  const missing =
    field === 'parent_requirement_id'
      ? copy.errorMissingParent
      : field === 'feature_node_id'
        ? copy.errorMissingFeature
        : copy.errorRefused;
  switch (reason) {
    case 'required':
      return copy.errorRequired;
    case 'length':
      return copy.errorTooLong;
    case 'format':
    case 'invalid_type':
      return field === 'external_ref' ? copy.errorReference : copy.errorFormat;
    case 'invalid_text':
      return copy.errorCharacters;
    case 'cycle':
      return copy.errorCycle;
    case 'unknown':
    case 'not_found':
    case 'reference':
      return missing;
    case 'too_large':
      return copy.errorTooLarge;
    default:
      return copy.errorRefused;
  }
}

/** A client rule names the fix more precisely than the server, so it wins while it applies. */
export function requirementFieldMessage(
  field: RequirementField,
  errors: ValidationErrors | null,
  serverReason: () => string | undefined,
): string | null {
  if (errors) return clientMessage(errors);
  const reason = serverReason();
  return reason ? serverMessage(field, reason) : null;
}
