// The command line: which command, the one target and the load shape. Refusals happen here,
// before any file is read or any request is sent.
import { parseArgs } from 'node:util';

import { checkApiUrl } from '@evidgate/cli/shared';

import { maxBatchEvents } from '../../../packages/cli/dist/batchLimits.js';
import { isLoopbackApiUrl } from '../../../packages/cli/dist/config.js';

import { Refusal } from './errors.js';

interface TargetOptions {
  /** The API root of the one host this run may contact. */
  readonly apiUrl: string;
  readonly fixture: string;
  readonly output: string;
}

export type Command =
  | (TargetOptions & {
      readonly name: 'burst';
      readonly events: number;
      readonly windowMs: number;
      readonly batchSize: number;
    })
  | (TargetOptions & { readonly name: 'refusals' });

const flags = {
  host: { type: 'string' },
  'synthetic-tenant': { type: 'boolean' },
  fixture: { type: 'string' },
  output: { type: 'string' },
  events: { type: 'string' },
  window: { type: 'string' },
  'batch-size': { type: 'string' },
} as const;

export function parseCommand(argv: readonly string[]): Command {
  const { positionals, values } = parse(argv);
  const [name, ...extra] = positionals;
  if ((name !== 'burst' && name !== 'refusals') || extra.length > 0) {
    throw new Refusal('usage: main.js burst|refusals --host H --synthetic-tenant --fixture F');
  }
  if (values.host === undefined) {
    throw new Refusal('--host is required and names the only host that is contacted');
  }
  if (values['synthetic-tenant'] !== true) {
    throw new Refusal('--synthetic-tenant is required: load is only sent to synthetic tenants');
  }
  const target = {
    apiUrl: apiUrlOf(values.host),
    fixture: required(values.fixture, '--fixture'),
    output: required(values.output, '--output'),
  };
  if (name === 'refusals') {
    return { name, ...target };
  }
  return {
    name,
    ...target,
    events: eventsOf(required(values.events, '--events')),
    windowMs: windowOf(required(values.window, '--window')),
    batchSize: batchSizeOf(values['batch-size']),
  };
}

function parse(argv: readonly string[]) {
  try {
    return parseArgs({ args: [...argv], options: flags, allowPositionals: true, strict: true });
  } catch (error) {
    throw new Refusal(error instanceof Error ? error.message : 'bad arguments');
  }
}

function required(value: string | undefined, flag: string): string {
  if (value === undefined || value === '') {
    throw new Refusal(`${flag} is required`);
  }
  return value;
}

/** `host[:port]` means https, except http for loopback; a scheme may be spelled out. */
function apiUrlOf(host: string): string {
  const spelled = host.includes('://') ? host : `https://${host}`;
  let candidate = spelled;
  if (!host.includes('://') && URL.canParse(spelled) && isLoopbackApiUrl(spelled)) {
    candidate = `http://${host}`;
  }
  const checked = checkApiUrl(candidate);
  if ('problem' in checked) {
    throw new Refusal(`--host ${checked.problem}`);
  }
  return checked.url;
}

function eventsOf(raw: string): number {
  const events = /^[1-9][0-9]*$/.test(raw) ? Number(raw) : Number.NaN;
  // A result is one test.started plus one test.finished, so the total is even.
  if (!Number.isSafeInteger(events) || events % 2 !== 0) {
    throw new Refusal('--events must be a positive even integer (started and finished pairs)');
  }
  return events;
}

const windowUnits: Readonly<Record<string, number>> = { ms: 1, s: 1000, m: 60_000 };

function windowOf(raw: string): number {
  const match = /^([1-9][0-9]*)(ms|s|m)$/.exec(raw);
  const scale = windowUnits[match?.[2] ?? ''];
  if (match === null || scale === undefined) {
    throw new Refusal('--window must be a positive duration like 60s, 500ms or 2m');
  }
  return Number(match[1]) * scale;
}

function batchSizeOf(raw: string | undefined): number {
  if (raw === undefined) {
    return maxBatchEvents;
  }
  const size = /^[1-9][0-9]*$/.test(raw) ? Number(raw) : Number.NaN;
  if (!Number.isSafeInteger(size) || size > maxBatchEvents) {
    throw new Refusal(`--batch-size must be 1..${maxBatchEvents}`);
  }
  return size;
}
