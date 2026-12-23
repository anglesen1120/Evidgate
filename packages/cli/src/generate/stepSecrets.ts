// Which parts of a read step are secret-shaped: a value to type or select, a field value to
// assert, the name of the element itself, or a URL path. Such a step is never bound or
// emitted; `mask` are the strings its title must not show (paths are masked in place).
import { keyLooksSecret } from '@evidgate/variant';

import { textLooksSecret } from './secretText.js';
import type { Action, Assertion } from './stepRules.js';

export interface StepSecrets {
  /** Strings the title masks, including a value typed into a password-like field. */
  readonly mask: readonly string[];
  /** True when the step must not be bound: it carries a secret value, name or path. */
  readonly secret: boolean;
}

function actionValues(action: Action): readonly string[] {
  switch (action.kind) {
    case 'goto':
      return [];
    case 'fill':
    case 'select':
      return [action.value, action.target.name].filter(textLooksSecret);
    default:
      return [action.target.name].filter(textLooksSecret);
  }
}

function assertionValues(assertion: Assertion | null): readonly string[] {
  if (assertion === null) return [];
  switch (assertion.kind) {
    case 'urlPath':
      return [];
    case 'fieldValue':
      return [assertion.value, assertion.name].filter(textLooksSecret);
    default:
      return [assertion.name].filter(textLooksSecret);
  }
}

/** A value typed into a field named like a password is treated like one typed into type=password. */
function passwordLikeValue(action: Action): readonly string[] {
  return action.kind === 'fill' && keyLooksSecret(action.target.name) ? [action.value] : [];
}

export function stepSecrets(action: Action, assertion: Assertion | null): StepSecrets {
  const values = [...actionValues(action), ...assertionValues(assertion)];
  const secretPath =
    (action.kind === 'goto' && textLooksSecret(action.path)) ||
    (assertion?.kind === 'urlPath' && textLooksSecret(assertion.path));
  const passwordLike = passwordLikeValue(action);
  return {
    mask: [...values, ...passwordLike],
    secret: values.length > 0 || secretPath || passwordLike.length > 0,
  };
}
