// Boundary cases for the fragment reader: the encoded, ambiguous and key-boundary fragments a
// mailed link or a hand-edited URL can carry.
import { LinkSecretStore } from './link-secret';

const TOKEN = ['synthetic', 'qa', 'secret'].join('-');

describe('LinkSecretStore QA boundaries', () => {
  const originalHref = location.href;
  const originalState: unknown = history.state;

  afterEach(() => {
    history.replaceState(originalState, '', originalHref);
  });

  function captureAt(url: string): { store: LinkSecretStore; arrived: unknown } {
    history.replaceState(null, '', url);
    const store = new LinkSecretStore();
    store.capture(window);
    return { store, arrived: store.arrived() };
  }

  it.each([
    ['empty value', '#t='],
    ['space value', '#t=%20'],
    ['trailing space', `#t=${TOKEN}%20`],
    ['raw space', `#t=${TOKEN} qa`],
    ['percent-encoded', '#t=tok%2Fabc'],
    ['double-encoded', '#t=tok%252Fabc'],
    ['plus sign', '#t=tok+abc'],
    ['base64 padding', '#t=abc=='],
    ['second parameter', `#t=${TOKEN}&x=1`],
    ['uppercase key', `#T=${TOKEN}`],
    ['wrong key', `#invite_token=${TOKEN}`],
    ['both keys, t first', `#t=${TOKEN}&invite_token=other`],
    ['both keys, invite first', `#invite_token=other&t=${TOKEN}`],
    ['label prefix', `#t=token:${TOKEN}`],
    ['513 characters', `#t=${'a'.repeat(513)}`],
    ['trailing separator', `#t=${TOKEN}#again`],
  ])('magic %s is an incomplete arrival and the fragment is stripped', (_name, hash) => {
    const { store } = captureAt(`/en/sign-in/magic${hash}`);

    expect(store.arrived()).toEqual({ kind: 'magic', token: null });
    expect(store.take('magic')).toEqual({ kind: 'magic', token: null });
    expect(location.hash).toBe('');
  });

  it.each([
    ['empty value', '#invite_token='],
    ['double-encoded', '#invite_token=evgi%252Fabc'],
    ['second parameter', `#invite_token=${TOKEN}&x=1`],
    ['uppercase key', `#INVITE_TOKEN=${TOKEN}`],
    ['wrong key', `#t=${TOKEN}`],
    ['both keys', `#t=other&invite_token=${TOKEN}`],
    ['513 characters', `#invite_token=${'a'.repeat(513)}`],
  ])('invite %s is an incomplete arrival and the fragment is stripped', (_name, hash) => {
    const { store } = captureAt(`/vi/invite${hash}`);

    expect(store.arrived()).toEqual({ kind: 'invite', token: null });
    expect(location.hash).toBe('');
  });

  it('accepts the boundary 1-character and 512-character url-safe tokens', () => {
    for (const token of ['a', 'Z'.repeat(512), `-_9${'b'.repeat(509)}`]) {
      const { store } = captureAt(`/sign-in/magic#t=${token}`);
      expect(store.take('magic')).toEqual({ kind: 'magic', token });
    }
  });

  it('reads only the fragment: a token in the query is left in place and never becomes an arrival', () => {
    for (const url of [
      `/en/sign-in/magic?t=${TOKEN}`,
      `/en/invite?invite_token=${TOKEN}`,
      `/en/sign-in/magic?t=${TOKEN}#t=${TOKEN}`,
    ]) {
      const { store } = captureAt(url);
      if (url.endsWith(`#t=${TOKEN}`)) {
        expect(store.take('magic')).toEqual({ kind: 'magic', token: TOKEN });
        expect(location.search).toBe(`?t=${TOKEN}`);
        expect(location.hash).toBe('');
      } else {
        expect(store.arrived(), url).toBeNull();
        expect(location.href).toContain(TOKEN);
      }
    }
  });

  it('keeps a bare # on a link path with no arrival', () => {
    history.replaceState(null, '', '/en/sign-in/magic#');
    const store = new LinkSecretStore();
    store.capture(window);
    expect(store.arrived()).toBeNull();
  });

  it('a second capture for the same kind replaces the first arrival, including with a malformed one', () => {
    const { store } = captureAt(`/en/sign-in/magic#t=${TOKEN}`);
    expect(store.arrived()).toEqual({ kind: 'magic', token: TOKEN });

    history.replaceState(null, '', '/en/sign-in/magic#t=bad%2Fvalue');
    store.capture(window);
    expect(store.arrived()).toEqual({ kind: 'magic', token: null });
    expect(store.take('magic')).toEqual({ kind: 'magic', token: null });

    history.replaceState(null, '', '/en/sign-in/magic#t=recovered');
    store.capture(window);
    expect(store.take('magic')).toEqual({ kind: 'magic', token: 'recovered' });
  });

  it('does not strip a fragment from the login page or a lookalike path', () => {
    for (const url of [
      `/en/login#t=${TOKEN}`,
      `/en/sign-in/magic-old#t=${TOKEN}`,
      `/en/invite/pending#invite_token=${TOKEN}`,
    ]) {
      const { store } = captureAt(url);
      expect(store.arrived(), url).toBeNull();
      expect(location.hash, url).toContain('=');
    }
  });
});
