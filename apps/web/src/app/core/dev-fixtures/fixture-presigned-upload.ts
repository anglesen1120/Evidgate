// The transfer of the `fixtures` build, which has no storage: the fixture upload URLs on the named
// host are answered in the browser. Any other URL runs the real transfer, so a target the browser
// cannot reach is reported exactly as production reports it.
import { sendPresigned, type PresignedUpload } from '../http/presigned-upload';

const STORAGE_HOST = 'fixture-storage.invalid';

export const fixturePresignedUpload: PresignedUpload = (request) => {
  const target = new URL(request.url);
  if (target.hostname !== STORAGE_HOST) return sendPresigned(request);
  if (request.signal.aborted) return Promise.resolve({ kind: 'aborted' });
  if (target.pathname.endsWith('/refused')) {
    return Promise.resolve({ kind: 'refused', status: 403 });
  }
  if (target.pathname.endsWith('/slow')) {
    // Part of the file arrives and the transfer stays open until the user cancels it.
    request.onProgress(Math.floor(request.body.size * 0.4));
    return new Promise((resolve) => {
      request.signal.addEventListener('abort', () => resolve({ kind: 'aborted' }), { once: true });
    });
  }
  request.onProgress(request.body.size);
  return Promise.resolve({ kind: 'sent' });
};
