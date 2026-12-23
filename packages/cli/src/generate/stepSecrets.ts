// Which parts of a read step are secret-shaped: a value to type or select, a field value to
// assert, the name of the element itself, or a URL path. Such a step is never bound or
// emitted; `values` are the strings its title must not show (paths are masked in place).
import { valueLooksSecret } from '@evidgate/variant';

import { pathLooksSecret } from './secretText.js';
import type { Action, Assertion } from './stepRules.js';

export interface StepSecrets {
  readonly values: readonly string[];
  readonly secret: boolean;
}

function actionValues(action: Action): readonly string[] {
  switch (action.kind) {
    case 'goto':
      return [];
    case 'fill':
    case 'select':
      return [action.value, action.target.name].filter(valueLooksSecret);
    default:
      return [action.target.name].filter(valueLooksSecret);
  }
}

function assertionValues(assertion: Assertion | null): readonly string[] {
  if (assertion === null) return [];
  switch (assertion.kind) {
    case 'urlPath':
      return [];
    case 'fieldValue':
      return [assertion.value, assertion.name].filter(valueLooksSecret);
    default:
      return [assertion.name].filter(valueLooksSecret);
  }
}

export function stepSecrets(action: Action, assertion: Assertion | null): StepSecrets {
  const values = [...actionValues(action), ...assertionValues(assertion)];
  const secretPath =
    (action.kind === 'goto' && pathLooksSecret(action.path)) ||
    (assertion?.kind === 'urlPath' && pathLooksSecret(assertion.path));
  return { values, secret: values.length > 0 || secretPath };
}
