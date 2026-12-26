// A signed-in dev member of the API, for the chain proof. It keeps its own cookie jar and
// never prints a cookie or a secret.
//
// The Api listens on plain loopback HTTP and trusts the loopback address as a proxy
// (EVIDGATE__FORWARDEDHEADERS__KNOWNPROXIES), so `X-Forwarded-Proto: https` is what lets
// POST /v1/dev/session issue its Secure-only cookies. A cookie jar of an HTTP library would
// not send `__Host-` cookies over http, so the Cookie header is written here.
import { randomUUID } from 'node:crypto';

const REQUEST_TIMEOUT_MS = 30_000;

export class MemberApi {
  #cookies = new Map();

  constructor(baseUrl, orgId) {
    this.baseUrl = baseUrl;
    this.orgId = orgId;
  }

  async signIn(secret) {
    await this.request('POST', '/v1/dev/session', { body: { secret }, status: 204 });
    if (!this.#cookies.has('__Host-evidgate_session') || !this.#cookies.has('XSRF-TOKEN')) {
      throw new Error('the dev sign-in did not issue the session and antiforgery cookies');
    }
  }

  get(path) {
    return this.request('GET', path, { status: 200 });
  }

  /** A mutation that the contract requires an Idempotency-Key for. */
  create(path, body, { status = 201, headers = {} } = {}) {
    return this.request('POST', path, {
      body,
      status,
      headers: { 'Idempotency-Key': randomUUID(), ...headers },
    });
  }

  /** `status` is one accepted code or a list of them. */
  async request(method, path, { body, headers = {}, status }) {
    const response = await fetch(`${this.baseUrl}${path}`, {
      method,
      headers: this.#headers(body, headers),
      body: body === undefined ? undefined : JSON.stringify(body),
      redirect: 'error',
      signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
    });
    this.#keepCookies(response);
    const text = await response.text();
    if (![status].flat().includes(response.status)) {
      throw new Error(`${method} ${path} answered ${response.status} ${problem(text)}`);
    }
    return text === '' ? undefined : JSON.parse(text);
  }

  #headers(body, extra) {
    const headers = {
      Accept: 'application/json',
      'X-Forwarded-Proto': 'https',
      'X-Evidgate-Org': this.orgId,
      ...extra,
    };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (this.#cookies.size > 0) {
      headers.Cookie = [...this.#cookies].map(([name, value]) => `${name}=${value}`).join('; ');
    }
    const xsrf = this.#cookies.get('XSRF-TOKEN');
    if (xsrf !== undefined) headers['X-XSRF-TOKEN'] = decodeURIComponent(xsrf);
    return headers;
  }

  #keepCookies(response) {
    for (const line of response.headers.getSetCookie()) {
      const pair = line.split(';', 1)[0];
      const at = pair.indexOf('=');
      const name = pair.slice(0, at).trim();
      const value = pair.slice(at + 1).trim();
      if (value === '') this.#cookies.delete(name);
      else this.#cookies.set(name, value);
    }
  }
}

/** The error code and the refused members; never the whole body. */
function problem(text) {
  try {
    const { error } = JSON.parse(text);
    const details = (error.details ?? [])
      .map((detail) => [detail.path, detail.reason].filter(Boolean).join(':'))
      .join(',');
    return `${error.code}${details === '' ? '' : ` (${details})`}`;
  } catch {
    return '';
  }
}
