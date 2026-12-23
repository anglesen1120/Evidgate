/** Localized bundles are siblings; retain any deployment prefix and the entire route suffix. */
export function localeBundlePath(baseURI: string, locale: string, route: string): string | null {
  return targetBundlePath(baseURI, locale.startsWith('vi') ? 'en' : 'vi', route);
}

/** The path of `route` in the sibling bundle of one language; null outside a localized deployment. */
export function targetBundlePath(
  baseURI: string,
  target: 'en' | 'vi',
  route: string,
): string | null {
  const base = new URL(baseURI).pathname;
  const segment = /(?:^|\/)(?:en|vi)\/$/.exec(base);
  if (segment === null) return null;
  const path = route.startsWith('/') ? route : `/${route}`;
  return `${base.slice(0, segment.index)}/${target}${path}`;
}
