import { describe, expect, it } from 'vitest';

import { nodeOrderTag } from './authoring-order-tag';

describe('nodeOrderTag', () => {
  // The server's unit test asserts the same vector, so a drift in either canonical form fails.
  it('matches the server order hash for siblings in any read order', async () => {
    const tag = await nodeOrderTag([
      { node_id: '018f0000-0000-7000-8000-000000000201', version: 1 },
      { node_id: '018f0000-0000-7000-8000-000000000101', version: 3 },
    ]);

    expect(tag).toBe(
      'order:sha256:1b3788af94204dd7b19fc70951330c6d3b5a76bcb5d2031a992839a78f9057b8',
    );
  });
});
