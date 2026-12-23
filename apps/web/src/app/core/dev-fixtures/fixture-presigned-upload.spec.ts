import { fixturePresignedUpload } from './fixture-presigned-upload';

describe('fixturePresignedUpload', () => {
  const run = (path: string, signal = new AbortController().signal) => {
    const progress: number[] = [];
    const outcome = fixturePresignedUpload({
      url: `https://fixture-storage.invalid${path}`,
      headers: {},
      body: new Blob(['0123456789']),
      signal,
      onProgress: (sent) => progress.push(sent),
    });
    return { outcome, progress };
  };

  it('answers the fixture URLs: stored, refused, and held open until cancelled', async () => {
    const sent = run('/upload/sent');
    expect(await sent.outcome).toEqual({ kind: 'sent' });
    expect(sent.progress).toEqual([10]);
    expect(await run('/upload/refused').outcome).toEqual({ kind: 'refused', status: 403 });

    const controller = new AbortController();
    const held = run('/upload/slow', controller.signal);
    expect(held.progress).toEqual([4]);
    controller.abort();
    expect(await held.outcome).toEqual({ kind: 'aborted' });
  });
});
