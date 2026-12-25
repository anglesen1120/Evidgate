/**
 * The one spelling a repository's address is compared in: host in lower case, no default port and no
 * trailing slash. Text that is no URL stays as it is and matches nothing.
 */
export function repositoryUrl(address: string): string {
  return (URL.canParse(address) ? new URL(address).href : address).replace(/\/+$/, '');
}
