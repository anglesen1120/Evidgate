// Strict readers over one stored snapshot, mirroring ReportPayloadReader.cs: a wrong shape throws.
export class ReportMalformedError extends Error {}

export type JsonObject = Record<string, unknown>;

export function asObject(value: unknown, field: string): JsonObject {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new ReportMalformedError(field);
  }
  return value as JsonObject;
}

export function property(parent: JsonObject, name: string): unknown {
  if (!Object.hasOwn(parent, name)) {
    throw new ReportMalformedError(name);
  }
  return parent[name];
}

export function items(parent: JsonObject, name: string): unknown[] {
  const value = property(parent, name);
  if (!Array.isArray(value)) {
    throw new ReportMalformedError(name);
  }
  return value;
}

export function objects(parent: JsonObject, name: string): JsonObject[] {
  return items(parent, name).map((item) => asObject(item, name));
}

export function stringValue(value: unknown, field: string): string {
  if (typeof value !== 'string') {
    throw new ReportMalformedError(field);
  }
  return value;
}

export function text(parent: JsonObject, name: string): string {
  return stringValue(property(parent, name), name);
}

export function strings(parent: JsonObject, name: string): string[] {
  return items(parent, name).map((item) => stringValue(item, name));
}

export function nullableText(parent: JsonObject, name: string): string | null {
  const value = property(parent, name);
  return value === null ? null : stringValue(value, name);
}

export function int(parent: JsonObject, name: string): number {
  const value = property(parent, name);
  if (
    typeof value !== 'number' ||
    !Number.isInteger(value) ||
    value < -2147483648 ||
    value > 2147483647
  ) {
    throw new ReportMalformedError(name);
  }
  return value;
}

// A table cell: null is empty, a string is its text, a number or boolean its JSON text.
export function cell(parent: JsonObject, name: string): string {
  const value = property(parent, name);
  if (value === null) {
    return '';
  }
  if (typeof value === 'string') {
    return value;
  }
  if (typeof value === 'number' || typeof value === 'boolean') {
    return String(value);
  }
  throw new ReportMalformedError(name);
}

export function child(parent: JsonObject, name: string): JsonObject {
  return asObject(property(parent, name), name);
}

export function cells(row: JsonObject, ...fields: string[]): string[] {
  return fields.map((field) => cell(row, field));
}
