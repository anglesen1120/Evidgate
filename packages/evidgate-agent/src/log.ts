// One JSON line per event. The fields are a closed set, so no token, key, secret value, repository
// address or test name has a place to go, and every line still passes the shared redactor.
import { escapeControlCharacters, redact } from '@evidgate/cli/shared';

export interface LogFields {
  readonly job_id?: string;
  readonly epoch?: number;
  readonly code?: string;
  readonly request_id?: string;
  readonly pointer?: string;
  readonly keyword?: string;
  readonly secret_ref?: string;
  /** A file's base name, never a path. */
  readonly name?: string;
  readonly count?: number;
}

export type Log = (event: string, fields?: LogFields) => void;

// Text the server or a document chose is cut, so no line grows without limit.
const maxFieldLength = 256;
// Listed here, not read from the object: a member outside `LogFields` never reaches the line.
const fieldNames = [
  'job_id',
  'epoch',
  'code',
  'request_id',
  'pointer',
  'keyword',
  'secret_ref',
  'name',
  'count',
] as const satisfies readonly (keyof LogFields)[];

export function createLog(write: (line: string) => void, wall: () => number = Date.now): Log {
  return (event, fields = {}) => {
    const line: Record<string, string | number> = { time: new Date(wall()).toISOString(), event };
    for (const name of fieldNames) {
      const value = fields[name];
      if (typeof value === 'number') {
        line[name] = value;
      } else if (typeof value === 'string') {
        line[name] = redact(value).slice(0, maxFieldLength);
      }
    }
    write(`${escapeControlCharacters(JSON.stringify(line))}\n`);
  };
}
