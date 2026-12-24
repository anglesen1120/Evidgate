// The redaction and character hygiene `ext.error_summary` applies to Playwright error text,
// shared with `ext.failed_locator` so both members treat terminal escapes and embedded URLs
// the same way. Nothing here guesses at value patterns beyond the URL userinfo/query.

/** CSI sequences (colours, cursor moves) and OSC sequences (hyperlinks, titles). */
export const ANSI_PATTERN =
  /\u001b\[[0-?]*[ -/]*[@-~]|\u001b\][^\u0007\u001b]*(?:\u0007|\u001b\\)?/g;

/**
 * A URL's userinfo and its query/fragment — Playwright's own first lines embed the call URL
 * (`page.goto: net::ERR_… at https://host/path?token=…`), which can carry a credential.
 * Scheme, host and path stay.
 */
export const URL_PATTERN = /\b([a-z][a-z0-9+.-]*:\/\/)([^\s/?#@]*@)?([^\s?#]*)([?#]\S*)?/gi;

/** `text` without CSI and OSC escape sequences. */
export function stripAnsi(text: string): string {
  return text.replace(ANSI_PATTERN, '');
}

/** The URL redaction of `error_summary`: userinfo and query/fragment become `[redacted]`. */
export function redactUrls(text: string): string {
  return text.replace(
    URL_PATTERN,
    (_match, scheme: string, userinfo: string | undefined, rest: string, tail?: string) =>
      `${scheme}${userinfo === undefined ? '' : '[redacted]@'}${rest}` +
      (tail === undefined ? '' : `${tail[0]}[redacted]`),
  );
}
