// The test-send answers: the 202 that queues one, and the read of its result.

import { object, optional, type Read, text, WireShapeError } from '../api/operator-wire';

const STATES = ['queued', 'provider_accepted', 'failed', 'suppressed'] as const;
export type MailTestState = (typeof STATES)[number];

export interface MailTest {
  readonly id: string;
  /** The mail settings revision the message is sent under. */
  readonly revisionId: string;
  readonly state: MailTestState;
  /** The server's code for a failed or suppressed message; absent otherwise. */
  readonly failureCode: string | null;
}

const state: Read<MailTestState> = (value) => {
  const known = STATES.find((candidate) => candidate === value);
  if (known === undefined) throw new WireShapeError('expected a test state');
  return known;
};

export const readMailTestWire: Read<MailTest> = (value) => {
  const body = object(value);
  return {
    id: text(body['id']),
    revisionId: text(body['revision_id']),
    state: state(body['state']),
    failureCode: optional(text)(body['failure_code']),
  };
};
