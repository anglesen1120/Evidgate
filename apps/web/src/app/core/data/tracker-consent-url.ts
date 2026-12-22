import type { TrackerConnectionDto } from '@evidgate/sdk';

export type TrackerProviderId = TrackerConnectionDto['provider'];

const CONSENT_HOSTS: Readonly<Record<TrackerProviderId, string>> = {
  jira_cloud: 'auth.atlassian.com',
  linear: 'linear.app',
};

/**
 * The consent URL the browser may be sent to, or null. The page follows a server-built address by
 * full-page navigation, so it first proves the address is the provider's own consent host: https,
 * no credentials, the default port and exactly that host (a suffix or lookalike is refused).
 * The returned string is the parsed, normalised form, never the raw input.
 */
export function trackerConsentUrl(provider: TrackerProviderId, raw: string): string | null {
  let url: URL;
  try {
    url = new URL(raw);
  } catch {
    return null;
  }
  const trimmed = raw.trim();
  const authority = /^[a-z][a-z0-9+.-]*:\/\/([^/?#\\]*)/i.exec(trimmed)?.[1] ?? '';
  const allowed =
    url.protocol === 'https:' &&
    !authority.includes('@') &&
    url.username === '' &&
    url.password === '' &&
    url.port === '' &&
    url.hostname === CONSENT_HOSTS[provider];
  return allowed ? url.href : null;
}
