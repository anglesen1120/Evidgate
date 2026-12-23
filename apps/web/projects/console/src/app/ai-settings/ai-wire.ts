// What the AI screen reads beside its two settings groups: the installed provider, the model catalog,
// the platform switch and what this operator may do. The models and the cap are read as groups.

import {
  flag,
  list,
  object,
  optional,
  type Read,
  text,
  WireShapeError,
} from '../api/operator-wire';

const MODES = ['disabled', 'shadow', 'enabled'] as const;
export type SwitchMode = (typeof MODES)[number];

export interface SystemSwitch {
  /** `null` while the platform switch has never been set. */
  readonly mode: SwitchMode | null;
  readonly reason: string | null;
  /** The operator id behind the last change. */
  readonly setBy: string | null;
  readonly at: string | null;
}

export interface AiSwitch extends SystemSwitch {
  /** The `ETag` to quote in `If-Match` with the next switch command. */
  readonly etag: string;
}

export interface AiOverview {
  /** `name` is the host the deployment reaches, or `null` without a provider. */
  readonly provider: { readonly name: string | null; readonly kind: string };
  /** Empty when the deployment installs no catalog. */
  readonly models: readonly string[];
  readonly systemSwitch: AiSwitch;
  readonly permissions: {
    readonly canRaiseCap: boolean;
    readonly canSetSwitch: boolean;
    readonly canEnable: boolean;
  };
}

const mode: Read<SwitchMode> = (value) => {
  const known = MODES.find((candidate) => candidate === value);
  if (known === undefined) throw new WireShapeError('expected a switch mode');
  return known;
};

export const readSwitchWire: Read<SystemSwitch> = (value) => {
  const body = object(value);
  return {
    mode: optional(mode)(body['mode']),
    reason: optional(text)(body['reason']),
    setBy: optional(text)(body['set_by']),
    at: optional(text)(body['at']),
  };
};

export const readAiOverviewWire: Read<AiOverview> = (value) => {
  const body = object(value);
  const provider = object(body['provider']);
  const systemSwitch = object(body['system_switch']);
  const permissions = object(body['permissions']);
  return {
    provider: { name: optional(text)(provider['name']), kind: text(provider['kind']) },
    models: list((entry) => text(object(entry)['id']))(object(body['catalog'])['models']),
    systemSwitch: { ...readSwitchWire(systemSwitch), etag: text(systemSwitch['etag']) },
    permissions: {
      canRaiseCap: flag(permissions['can_raise_cap']),
      canSetSwitch: flag(permissions['can_set_switch']),
      canEnable: flag(permissions['can_enable']),
    },
  };
};
