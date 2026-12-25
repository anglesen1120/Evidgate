// A log whose lines the test can read back.
import { createLog, type Log } from './log.js';

export interface LogSink {
  readonly log: Log;
  /** Every raw line written, newline included. */
  readonly lines: string[];
  /** Each line parsed as the JSON object it must be. */
  events(): Record<string, unknown>[];
}

export function createLogSink(
  wall: () => number = () => Date.parse('2026-01-01T00:00:00.000Z'),
): LogSink {
  const lines: string[] = [];
  return {
    log: createLog((line) => lines.push(line), wall),
    lines,
    events: () => lines.map((line) => JSON.parse(line) as Record<string, unknown>),
  };
}
