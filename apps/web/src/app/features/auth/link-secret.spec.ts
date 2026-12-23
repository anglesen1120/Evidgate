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

  it('marks a malformed fragment as no token for this link and still strips it', () => {
    for (const hash of [
      '#foo',
      '#t=',
      '#t=bad!char',
      `#t=${'a'.repeat(513)}`,
      `#invite_token=${TOKEN}`,
    ]) {
      open(`/sign-in/magic${hash}`);
      const store = new LinkSecretStore();

      store.capture(window);

      expect(store.arrived()).toEqual({ kind: 'magic', token: null });
      expect(location.hash).toBe('');
    }
  });

  it('accepts a 512-character token and the url-safe alphabet', () => {
    const token = `${'a'.repeat(509)}_-9`;
    open(`/sign-in/magic#t=${token}`);
    const store = new LinkSecretStore();

    store.capture(window);

    expect(store.take('magic')).toEqual({ kind: 'magic', token });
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
