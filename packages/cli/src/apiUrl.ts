// The rule for an Evidgate API root, shared by every customer-side program: https, or http to this host
// only, so a credential never crosses a network in clear text.
const loopbackHosts: Record<string, true> = {
  localhost: true,
  '127.0.0.1': true,
  '[::1]': true,
};

/** True when `apiUrl` targets one of the loopback hosts `http:` is allowed on. */
export function isLoopbackApiUrl(apiUrl: string): boolean {
  return loopbackHosts[new URL(apiUrl).hostname] === true;
}

/**
 * The API root without a trailing slash, or why the value is refused. The value is never part of the
 * problem text because it may carry credentials.
 */
export function checkApiUrl(
  value: string,
): { readonly url: string } | { readonly problem: string } {
  if (value.includes('?') || value.includes('#')) {
    return { problem: 'must not contain a query or fragment' };
  }
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    return { problem: 'is not an absolute URL' };
  }
  if (url.username !== '' || url.password !== '') {
    return { problem: 'must not contain userinfo' };
  }
  if (url.protocol === 'http:') {
    if (loopbackHosts[url.hostname] !== true) {
      return {
        problem: 'http: is only allowed for loopback hosts (localhost, 127.0.0.1, [::1])',
      };
    }
  } else if (url.protocol !== 'https:') {
    return { problem: `unsupported scheme '${url.protocol}' (expected https:)` };
  }
  return { url: `${url.origin}${url.pathname.replace(/\/+$/, '')}` };
}
