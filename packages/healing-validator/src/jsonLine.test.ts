import { PassThrough } from 'node:stream';

import { describe, expect, it, vi } from 'vitest';

import { MAX_JSON_DEPTH, MAX_REQUEST_BYTES, parseJsonLine, readBoundedInput } from './jsonLine.js';

const bytes = (text: string): Uint8Array => Buffer.from(text, 'utf8');
const nested = (depth: number): string => `${'['.repeat(depth)}${']'.repeat(depth)}`;

describe('parseJsonLine', () => {
  it.each([
    ['no terminator', '{"a":1}'],
    ['a line feed', '{"a":1}\n'],
    ['a carriage return and line feed', '{"a":1}\r\n'],
  ])('OneLineWith%s_Parsed_GivesItsValue', (_name, text) => {
    expect(parseJsonLine(bytes(text))).toEqual({ ok: true, value: { a: 1 } });
  });

  it.each([
    ['nothing', ''],
    ['only a terminator', '\n'],
    ['two lines', '{"a":1}\n{"a":1}\n'],
    ['a blank second line', '{"a":1}\n\n'],
    ['a line break between tokens', '{"a":\n1}'],
    ['a lone carriage return', '{"a":1}\r'],
    ['a byte order mark', '\uFEFF{"a":1}'],
    ['text that is not JSON', '{"a":'],
    ['a second value', '{"a":1}{"a":1}'],
    ['an unterminated string', '{"a'],
    ['a repeated key', '{"a":1,"a":2}'],
    ['a repeated key deep inside', '{"a":[{"b":1,"c":{"d":1,"d":2}}]}'],
    ['a key repeated through an escape', '{"a":1,"\\u0061":2}'],
    ['a prototype key', '{"__proto__":{}}'],
    ['an escaped prototype key', '{"a":{"\\u005f_proto__":1}}'],
    ['a lone surrogate in a value', '{"a":["\\ud800"]}'],
    ['a lone surrogate in a key', '{"\\udc00":1}'],
    ['nesting past the limit', nested(MAX_JSON_DEPTH + 1)],
    ['nesting far past the limit', nested(200_000)],
  ])('%s_Parsed_IsRefused', (_name, text) => {
    expect(parseJsonLine(bytes(text))).toEqual({ ok: false, code: 'input_invalid' });
  });

  it('BytesThatAreNotUtf8_Parsed_AreRefused', () => {
    const latin1 = Buffer.from('{"a":"\xE9"}', 'latin1');

    expect(parseJsonLine(latin1)).toEqual({ ok: false, code: 'input_invalid' });
  });

  it.each([
    ['nesting at the limit', nested(MAX_JSON_DEPTH)],
    ['brackets inside a string', JSON.stringify({ a: '['.repeat(100) })],
    ['the same key in sibling objects', '[{"a":1},{"a":1}]'],
    ['a key that is also a value', '{"a":"b","b":"a"}'],
    ['a surrogate pair', '{"a":"\\ud83d\\ude00"}'],
  ])('%s_Parsed_IsAccepted', (_name, text) => {
    expect(parseJsonLine(bytes(text)).ok).toBe(true);
  });

  it('LineAtTheByteLimit_Parsed_IsAccepted', () => {
    const line = `"${'a'.repeat(MAX_REQUEST_BYTES - 2)}"\r\n`;

    expect(parseJsonLine(bytes(line)).ok).toBe(true);
  });

  it('LineOneByteOverTheLimit_Parsed_IsTooLarge', () => {
    const line = `"${'a'.repeat(MAX_REQUEST_BYTES - 1)}"`;

    expect(parseJsonLine(bytes(line))).toEqual({ ok: false, code: 'patch_too_large' });
  });
});

describe('readBoundedInput', () => {
  it('EndedStream_Read_GivesItsBytes', async () => {
    const stream = new PassThrough();
    const read = readBoundedInput(stream, 10_000);
    stream.write('{"a":');
    stream.end('1}\n');

    expect(await read).toEqual({ kind: 'bytes', bytes: Buffer.from('{"a":1}\n') });
  });

  it('StreamPastTheLimitThatNeverEnds_Read_StopsAsTooLarge', async () => {
    const stream = new PassThrough();
    const read = readBoundedInput(stream, 10_000);
    stream.write(Buffer.alloc(MAX_REQUEST_BYTES + 3, 'a'));

    expect(await read).toEqual({ kind: 'too_large' });
    expect(stream.destroyed).toBe(true);
  });

  it('StreamThatNeverEnds_Read_StopsAtTheDeadline', async () => {
    vi.useFakeTimers();
    try {
      const stream = new PassThrough();
      const read = readBoundedInput(stream, 3_000);
      stream.write('{"a":1}\n');
      vi.advanceTimersByTime(3_000);

      expect(await read).toEqual({ kind: 'timeout' });
      expect(stream.destroyed).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });
});
