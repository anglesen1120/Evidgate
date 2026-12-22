import { targetBundlePath } from '../../../shell/layout/locale-switcher.component';

/**
 * The address a public reader opens: the report language's bundle, with the token in the fragment
 * so it is never part of a request line or a server log.
 */
export function reportShareUrl(baseURI: string, language: 'en' | 'vi', token: string): string {
  const base = new URL(baseURI);
  const path =
    targetBundlePath(baseURI, language, 'shared/report') ?? `${base.pathname}shared/report`;
  return `${base.origin}${path}#${encodeURIComponent(token)}`;
}
