import { TestBed } from '@angular/core/testing';

import { LINK_SECRETS, LinkSecretStore, watchLinkSecrets } from './link-secret';

const TOKEN = ['synthetic', 'link', 'secret'].join('-');

describe('LinkSecretStore', () => {
  const originalHref = location.href;
  const originalState: unknown = history.state;

  afterEach(() => {
    history.replaceState(originalState, '', originalHref);
    TestBed.resetTestingModule();
  });

  function open(url: string, state: unknown = null): void {
    history.replaceState(state, '', url);
  }

  it('captures the magic token, removes only the fragment and keeps the history state', () => {
    open(`/en/sign-in/magic/?returnUrl=%2F#t=${TOKEN}`, { keep: 'me' });
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.arrived()).toEqual({ kind: 'magic', token: TOKEN });
    expect(location.pathname).toBe('/en/sign-in/magic/');
    expect(location.search).toBe('?returnUrl=%2F');
    expect(location.hash).toBe('');
    expect(history.state).toEqual({ keep: 'me' });
  });

  it('accepts the locale prefix with or without a trailing slash and with a plain root path', () => {
    for (const path of ['/sign-in/magic', '/vi/sign-in/magic', '/en/sign-in/magic/']) {
      open(`${path}#t=${TOKEN}`);
      const store = new LinkSecretStore();
      store.capture(window);
      expect(store.take('magic')).toEqual({ kind: 'magic', token: TOKEN });
      expect(location.hash).toBe('');
    }
  });

  it('captures an invite token from the invite landing path', () => {
    open(`/vi/invite/#invite_token=${TOKEN}`);
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.arrived()).toEqual({ kind: 'invite', token: TOKEN });
    expect(location.pathname).toBe('/vi/invite/');
    expect(location.hash).toBe('');
  });

  it.each([
    ['unknown key', '#foo'],
    ['empty value', '#t='],
    ['encoded space', `#t=${TOKEN}%20`],
    ['raw space', `#t=${TOKEN} more`],
    ['character outside the alphabet', '#t=bad!char'],
    ['percent-encoded', '#t=tok%2Fabc'],
    ['double-encoded', '#t=tok%252Fabc'],
    ['plus sign', '#t=tok+abc'],
    ['base64 padding', '#t=abc=='],
    ['second parameter', `#t=${TOKEN}&x=1`],
    ['uppercase key', `#T=${TOKEN}`],
    ['invite key', `#invite_token=${TOKEN}`],
    ['both keys, token first', `#t=${TOKEN}&invite_token=other`],
    ['both keys, invite first', `#invite_token=other&t=${TOKEN}`],
    ['label prefix', `#t=token:${TOKEN}`],
    ['513 characters', `#t=${'a'.repeat(513)}`],
    ['trailing separator', `#t=${TOKEN}#again`],
  ])('marks a magic fragment with %s as no token and still strips it', (_name, hash) => {
    open(`/en/sign-in/magic${hash}`);
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.take('magic')).toEqual({ kind: 'magic', token: null });
    expect(location.hash).toBe('');
  });

  it.each([
    ['empty value', '#invite_token='],
    ['double-encoded', '#invite_token=evgi%252Fabc'],
    ['second parameter', `#invite_token=${TOKEN}&x=1`],
    ['uppercase key', `#INVITE_TOKEN=${TOKEN}`],
    ['magic key', `#t=${TOKEN}`],
    ['both keys', `#t=other&invite_token=${TOKEN}`],
    ['513 characters', `#invite_token=${'a'.repeat(513)}`],
  ])('marks an invite fragment with %s as no token and still strips it', (_name, hash) => {
    open(`/vi/invite${hash}`);
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.arrived()).toEqual({ kind: 'invite', token: null });
    expect(location.hash).toBe('');
  });

  it('accepts 1 and 512 character tokens of the url-safe alphabet', () => {
    for (const token of ['a', `${'a'.repeat(509)}_-9`]) {
      open(`/sign-in/magic#t=${token}`);
      const store = new LinkSecretStore();

      store.capture(window);

      expect(store.take('magic')).toEqual({ kind: 'magic', token });
    }
  });

  it('reads the fragment only, never a token in the query', () => {
    open(`/en/sign-in/magic?t=${TOKEN}`);
    const ignored = new LinkSecretStore();
    ignored.capture(window);
    expect(ignored.arrived()).toBeNull();
    expect(location.search).toBe(`?t=${TOKEN}`);

    open(`/en/invite?invite_token=query-value#invite_token=${TOKEN}`);
    const store = new LinkSecretStore();
    store.capture(window);
    expect(store.take('invite')).toEqual({ kind: 'invite', token: TOKEN });
    expect(location.search).toBe('?invite_token=query-value');
    expect(location.hash).toBe('');
  });

  it('takes a bare # as no arrival', () => {
    open('/en/sign-in/magic#');
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.arrived()).toBeNull();
  });

  it('replaces the held arrival on the next capture, a malformed one included', () => {
    open(`/en/sign-in/magic#t=${TOKEN}`);
    const store = new LinkSecretStore();
    store.capture(window);

    open('/en/sign-in/magic#t=bad%2Fvalue');
    store.capture(window);
    expect(store.arrived()).toEqual({ kind: 'magic', token: null });

    open('/en/sign-in/magic#t=next-value');
    store.capture(window);
    expect(store.take('magic')).toEqual({ kind: 'magic', token: 'next-value' });
  });

  it('leaves a link path with no fragment with no arrival and the URL unchanged', () => {
    open('/en/sign-in/magic?returnUrl=%2F');
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.arrived()).toBeNull();
    expect(location.pathname).toBe('/en/sign-in/magic');
    expect(location.search).toBe('?returnUrl=%2F');
  });

  it('leaves any other path and its fragment untouched', () => {
    for (const url of [
      `/login#t=${TOKEN}`,
      `/sign-in/magicx#t=${TOKEN}`,
      `/invite/pending#t=${TOKEN}`,
    ]) {
      open(url);
      const store = new LinkSecretStore();

      store.capture(window);

      expect(store.arrived()).toBeNull();
      expect(location.hash).not.toBe('');
    }
  });

  it('returns an arrival once and forgets it', () => {
    open(`/sign-in/magic#t=${TOKEN}`);
    const store = new LinkSecretStore();
    store.capture(window);

    expect(store.take('invite')).toBeNull();
    expect(store.arrived()).not.toBeNull();
    expect(store.take('magic')).toEqual({ kind: 'magic', token: TOKEN });
    expect(store.arrived()).toBeNull();
    expect(store.take('magic')).toBeNull();
  });

  it('watchLinkSecrets fills the root store and recaptures on hashchange and popstate', () => {
    const store = TestBed.inject(LINK_SECRETS);
    open(`/vi/invite#invite_token=${TOKEN}`);

    watchLinkSecrets(window);
    expect(location.hash).toBe('');
    expect(store.take('invite')).toEqual({ kind: 'invite', token: TOKEN });

    open(`/sign-in/magic#t=${TOKEN}`);
    window.dispatchEvent(new Event('hashchange'));
    expect(location.hash).toBe('');
    expect(store.take('magic')).toEqual({ kind: 'magic', token: TOKEN });

    open(`/sign-in/magic#t=${TOKEN}`);
    window.dispatchEvent(new Event('popstate'));
    expect(store.take('magic')).toEqual({ kind: 'magic', token: TOKEN });
  });
});
