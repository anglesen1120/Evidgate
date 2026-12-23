// The two settings groups of the AI screen: models with the provider key, and the daily spend cap,
// which has a publish route of its own.

import { ApiRequestError } from '@web/core/http/api-error';

import { unreadableAnswer } from '../api/operator-api';
import { readSettingsWire } from '../api/operator-wire';
import {
  fieldText,
  inForce,
  type SettingsField,
  type SettingsGroup,
  shownValue,
} from '../settings/settings-group';

export const CAP_FIELD = 'daily_cap_micro';
/** The stored number that means no ceiling is set. */
export const NO_CEILING = Number.MAX_SAFE_INTEGER;

function modelField(name: string, label: string, choices: () => readonly string[]): SettingsField {
  return {
    kind: 'choice',
    name,
    label,
    choices,
    invalid: $localize`:@@console.ai.model-invalid:Choose a model from the catalog. Nothing was saved.`,
    placeholder: $localize`:@@console.ai.model-placeholder:Choose a model`,
    outside: (value) => $localize`:@@console.ai.model-outside:${value}:model: (not in the catalog)`,
    fixed: $localize`:@@console.ai.model-fixed:No model catalog is installed, so this model cannot be changed here.`,
  };
}

function keyRefusal(reason: string): string | null {
  switch (reason) {
    case 'not_verified':
      return $localize`:@@console.ai.key-refused:The provider did not accept this key, so it was not stored. The key in use is unchanged.`;
    case 'provider_disabled':
      return $localize`:@@console.ai.key-no-provider:No AI provider is installed, so a key cannot be checked. Nothing was saved.`;
    case 'invalid':
      return $localize`:@@console.ai.key-invalid:This is not a usable API key. Check for spaces or line breaks. The key in use is unchanged.`;
    case 'healing_disabled':
      return $localize`:@@console.ai.key-stopped:A new key is checked with a model call, and AI is stopped. Restore AI first. Nothing was saved.`;
    case 'model_required':
      return $localize`:@@console.ai.key-no-model:Choose a model first: the key is checked with a call to it. Nothing was saved.`;
    default:
      return null;
  }
}

export function aiModelsGroup(choices: () => readonly string[]): SettingsGroup {
  const context = $localize`:@@console.ai.models-title:Provider and model`;
  return {
    id: 'ai',
    anchor: 'ai-models',
    title: context,
    formTitle: context,
    context,
    publishLabel: $localize`:@@console.ai.publish:Publish`,
    description: '',
    changeColumn: $localize`:@@console.ai.models-change:Change (small, large model)`,
    namesSource: true,
    fields: [
      modelField('small_model', $localize`:@@console.ai.small-model:Small model`, choices),
      {
        ...modelField('large_model', $localize`:@@console.ai.large-model:Large model`, choices),
        hint: $localize`:@@console.ai.model-hint:The catalog ships with the installed adapter; no free-form names.`,
      },
    ],
    secrets: [
      {
        name: 'provider_key',
        label: $localize`:@@console.ai.key:API key`,
        consent: {
          title: $localize`:@@console.ai.consent-title:Use a new API key?`,
          body: $localize`:@@console.ai.consent-body:From the next AI call, requests of every organization are sent with this key. The one in use now is no longer used.`,
        },
        refusal: keyRefusal,
      },
    ],
    published: () => ({
      heading: $localize`:@@console.ai.published-title:Published`,
      body: $localize`:@@console.ai.published:The change applies from the next AI call. Any secret you typed has been cleared.`,
    }),
  };
}

export function aiCapGroup(): SettingsGroup {
  const context = $localize`:@@console.ai.cap-title:Daily spend cap (platform)`;
  const publishLabel = $localize`:@@console.ai.save-cap:Save cap`;
  const cap: SettingsField = {
    kind: 'number',
    name: CAP_FIELD,
    label: $localize`:@@console.ai.cap:Cap (integer micro-units)`,
    hint: $localize`:@@console.ai.cap-hint:Counted per UTC day. Changing the cap does not reset today's spend. Alert at 80%, once a day.`,
    invalid: $localize`:@@console.ai.cap-invalid:Enter a whole number of 0 or more. The current cap is still in use.`,
    min: 0,
    max: NO_CEILING - 1,
    unset: { from: NO_CEILING, label: $localize`:@@console.ai.cap-unset:Not published` },
  };
  return {
    id: 'ai.spend',
    anchor: 'ai-cap',
    title: context,
    formTitle: context,
    context,
    publishLabel,
    description: '',
    changeColumn: $localize`:@@console.ai.cap-change:Change (micro-units)`,
    namesSource: true,
    fields: [cap],
    // The console cannot raise a cap, so no save of a new value can be taken back here.
    confirmation(view, draft) {
      const stored = inForce(view, CAP_FIELD);
      const next = Number(draft[CAP_FIELD]);
      if (next === stored) return null;
      const from = shownValue(cap, stored);
      const change = $localize`:@@console.ai.cap-confirm-body:Daily cap in micro-units: now ${from}:old:, new ${next}:new:. The cap cannot be raised again from the console.`;
      return {
        title: $localize`:@@console.ai.cap-confirm-title:Save the new spend cap?`,
        body:
          next === 0
            ? `${change} ${$localize`:@@console.ai.cap-confirm-zero:With a cap of 0, every AI call will be refused.`}`
            : change,
        confirmLabel: publishLabel,
      };
    },
    published: (_, values) => ({
      heading: $localize`:@@console.ai.cap-saved-title:Spend cap saved`,
      body: $localize`:@@console.ai.cap-saved:The new cap of ${fieldText(values[CAP_FIELD])}:cap: micro-units applies to the next AI call. Today's spend is not reset.`,
    }),
    async write(api, fields, etag) {
      const answer = await api.call('PUT', '/ai-spend/global-cap', readSettingsWire, {
        body: fields,
        etag,
      });
      if (answer.etag === null) throw new ApiRequestError(unreadableAnswer(200));
      return { view: answer.value, etag: answer.etag };
    },
  };
}
