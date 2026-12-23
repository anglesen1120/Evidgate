// The full-page address that starts a workforce sign-in and comes back to a console route.

const START = '/internal/operator/auth/start';
// Segments are separated by exactly one slash, so a hostile value cannot make the match backtrack.
const CONSOLE_PATH = /^\/internal\/operator\/console\/(?:[A-Za-z0-9_-]+(?:\/[A-Za-z0-9_-]+)*\/?)?$/;

export function isConsolePath(path: string): boolean {
  return CONSOLE_PATH.test(path);
}

/** The path of `route` in this bundle, or `null` when it is not a plain console route. */
export function consolePath(baseURI: string, route: string): string | null {
  const [plain] = route.split(/[?#]/, 1);
  const path = new URL(`.${plain ?? ''}`, baseURI).pathname;
  return isConsolePath(path) ? path : null;
}

export function signInHref(returnPath: string | null): string {
  return returnPath === null ? START : `${START}?returnUrl=${encodeURIComponent(returnPath)}`;
}
