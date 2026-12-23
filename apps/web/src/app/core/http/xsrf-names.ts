/**
 * XSRF double-submit names (T38): the API sets the readable `XSRF-TOKEN` cookie and keeps the
 * session cookie `HttpOnly`; Angular's interceptor copies the cookie into the `X-XSRF-TOKEN`
 * header on same-origin mutations and skips GET/HEAD by itself. The names are 00 §9.1's, not
 * Angular's defaults assumed: pinning them makes a server-side rename a review fact instead of a
 * 403 `csrf_failed` at runtime.
 */
export const XSRF_COOKIE_NAME = 'XSRF-TOKEN';
export const XSRF_HEADER_NAME = 'X-XSRF-TOKEN';
