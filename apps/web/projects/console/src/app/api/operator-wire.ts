// The operator routes are not in the public OpenAPI document, so their wire shapes are declared
// here and checked at the boundary: a renamed member fails the read instead of rendering blank.

export interface OperatorSession {
  readonly displayId: string;
  readonly idleExpiresAt: string;
  readonly absoluteExpiresAt: string;
  /** Whether the server still takes a secret or a guarded command from this sign-in. */
  readonly signedInRecently: boolean;
}

export interface SettingsRevision {
  readonly id: string;
  readonly seq: number;
  readonly actorType: string;
  /** `null` for the revision the server wrote from its configured value. */
  readonly actorId: string | null;
  readonly requestId: string | null;
  readonly createdAt: string;
}

export interface SettingsSecretStatus {
  readonly configured: boolean;
  readonly rotatedAt: string | null;
}

/** What consumers of a field use now, which differs from the stored value until something is published. */
export interface AppliedValue {
  readonly value: unknown;
  readonly source: 'deployment' | 'revision';
}

export interface SettingsView {
  readonly group: string;
  readonly schemaVersion: number;
  readonly revision: SettingsRevision;
  readonly fields: Readonly<Record<string, unknown>>;
  /** Empty for a group whose answer names no applied values: the stored fields are then in force. */
  readonly applied: Readonly<Record<string, AppliedValue>>;
  readonly secrets: Readonly<Record<string, SettingsSecretStatus>>;
}

export interface SettingsHistoryItem extends SettingsRevision {
  readonly predecessorId: string | null;
  readonly schemaVersion: number;
  readonly before: Readonly<Record<string, unknown>> | null;
  readonly after: Readonly<Record<string, unknown>>;
  readonly previousHash: string | null;
  readonly newHash: string;
  readonly changedSecrets: readonly string[];
}

export interface SettingsHistoryPage {
  readonly items: readonly SettingsHistoryItem[];
  readonly nextCursor: string | null;
}

export type Read<T> = (value: unknown) => T;

export class WireShapeError extends Error {}

export function object(value: unknown): Readonly<Record<string, unknown>> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new WireShapeError('expected an object');
  }
  return value as Readonly<Record<string, unknown>>;
}

export const text: Read<string> = (value) => {
  if (typeof value !== 'string') throw new WireShapeError('expected a string');
  return value;
};

export const whole: Read<number> = (value) => {
  if (!Number.isSafeInteger(value)) throw new WireShapeError('expected a whole number');
  return value as number;
};

export const flag: Read<boolean> = (value) => {
  if (typeof value !== 'boolean') throw new WireShapeError('expected a boolean');
  return value;
};

// The server omits or nulls an absent member; both read as null, a wrong type does not.
export function optional<T>(read: Read<T>): Read<T | null> {
  return (value) => (value === null || value === undefined ? null : read(value));
}

export function list<T>(read: Read<T>): Read<T[]> {
  return (value) => {
    if (!Array.isArray(value)) throw new WireShapeError('expected an array');
    return value.map(read);
  };
}

export const readSessionWire: Read<OperatorSession> = (value) => {
  const body = object(value);
  return {
    displayId: text(body['display_id']),
    idleExpiresAt: text(body['idle_expires_at']),
    absoluteExpiresAt: text(body['absolute_expires_at']),
    signedInRecently: flag(body['signed_in_recently']),
  };
};

export const readRevisionWire: Read<SettingsRevision> = (value) => {
  const body = object(value);
  return {
    id: text(body['id']),
    seq: whole(body['seq']),
    actorType: text(body['actor_type']),
    actorId: optional(text)(body['actor_id']),
    requestId: optional(text)(body['request_id']),
    createdAt: text(body['created_at']),
  };
};

const secretStatus: Read<SettingsSecretStatus> = (value) => {
  const body = object(value);
  return { configured: flag(body['configured']), rotatedAt: optional(text)(body['rotated_at']) };
};

function mapOf<T>(read: Read<T>): Read<Record<string, T>> {
  return (value) =>
    Object.fromEntries(Object.entries(object(value)).map(([name, entry]) => [name, read(entry)]));
}

export const readSecretsWire: Read<Record<string, SettingsSecretStatus>> = mapOf(secretStatus);

const applied: Read<AppliedValue> = (value) => {
  const body = object(value);
  const source = text(body['source']);
  if (source !== 'deployment' && source !== 'revision') {
    throw new WireShapeError('expected deployment or revision');
  }
  if (body['value'] === undefined) throw new WireShapeError('expected a value');
  return { value: body['value'], source };
};

export const readAppliedWire: Read<Record<string, AppliedValue>> = mapOf(applied);

export const readSettingsWire: Read<SettingsView> = (value) => {
  const body = object(value);
  return {
    group: text(body['group']),
    schemaVersion: whole(body['schema_version']),
    revision: readRevisionWire(body['revision']),
    fields: object(body['fields']),
    applied: optional(readAppliedWire)(body['applied']) ?? {},
    secrets: readSecretsWire(body['secrets']),
  };
};

const historyItem: Read<SettingsHistoryItem> = (value) => {
  const body = object(value);
  return {
    ...readRevisionWire(body),
    predecessorId: optional(text)(body['predecessor_id']),
    schemaVersion: whole(body['schema_version']),
    before: optional(object)(body['before']),
    after: object(body['after']),
    previousHash: optional(text)(body['previous_hash']),
    newHash: text(body['new_hash']),
    changedSecrets: list(text)(body['changed_secrets']),
  };
};

export const readHistoryWire: Read<SettingsHistoryPage> = (value) => {
  const body = object(value);
  return {
    items: list(historyItem)(body['items']),
    nextCursor: optional(text)(body['next_cursor']),
  };
};
