// The published protocol fixtures: other components build against them, so the schemas and the
// built executable must both answer exactly as they say.
import { describe, expect, it } from 'vitest';

import { contract, responseOf, runNode, schemaErrors } from './cli.testing.js';

interface Case {
  readonly name: string;
  readonly request?: unknown;
  readonly response?: unknown;
}

function cases(file: string): readonly Case[] {
  // A committed file of this repository; the schema assertions below check what is in it.
  const fixture = contract(`fixtures/${file}.json`) as { readonly cases: readonly Case[] };
  return fixture.cases;
}

const goldenResponses = new Map(
  cases('validation-response.golden').map(({ name, response }) => [name, response]),
);

// Answers to a line that is no request at all, so they have no request fixture.
const transport: readonly (readonly [string, string])[] = [
  ['request_refused', ''],
  ['request_too_large', 'a'.repeat(2 * 1_048_576)],
];

describe('the golden fixtures', () => {
  it.each(cases('validation-request.golden'))(
    '$name_Sent_AnswersTheGoldenResponse',
    async ({ name, request }) => {
      expect(schemaErrors('request', request)).toBe('');

      const run = await runNode(`${JSON.stringify(request)}\n`);

      expect(responseOf(run)).toEqual(goldenResponses.get(name));
      expect(run.status).toBe(0);
    },
  );

  it.each(transport)('%s_Sent_AnswersTheGoldenResponse', async (name, input) => {
    const run = await runNode(input);

    expect(responseOf(run)).toEqual(goldenResponses.get(name));
    expect(run.status).toBe(2);
  });

  it('EveryGoldenResponse_HasItsInput', () => {
    const inputs = [
      ...cases('validation-request.golden').map(({ name }) => name),
      ...transport.map(([name]) => name),
    ];

    expect([...goldenResponses.keys()].sort()).toEqual(inputs.sort());
  });
});

describe('the refused fixtures', () => {
  it.each(cases('validation-request.refused'))(
    '$name_Sent_IsRefusedByTheSchemaAndTheExecutable',
    async ({ request }) => {
      expect(schemaErrors('request', request)).not.toBe('');

      const run = await runNode(`${JSON.stringify(request)}\n`);

      expect(responseOf(run)).toMatchObject({ reason_code: 'input_invalid' });
      expect(run.status).toBe(2);
    },
  );

  it.each(cases('validation-response.refused'))(
    '$name_Read_IsRefusedByTheSchema',
    ({ response }) => {
      expect(schemaErrors('response', response)).not.toBe('');
    },
  );
});
