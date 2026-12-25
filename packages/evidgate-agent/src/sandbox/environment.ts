// The environment of a job's containers is a closed list built here. Nothing of the agent's own
// environment is a source of it.
import type { SecretValue } from '../secrets.js';

import { proxyAlias } from './containerArgs.js';
import { proxyPort } from './squid.js';

/**
 * Every proxy variable is set, also the unused ones empty: the runtime's own configuration can
 * otherwise put the host's proxy, with its password, into a container.
 */
export function proxyEnvironment(): Readonly<Record<string, string>> {
  const proxy = `http://${proxyAlias}:${String(proxyPort)}`;
  const direct = 'localhost,127.0.0.1,::1';
  return {
    // Node's own clients honour the proxy variables only when told to.
    NODE_USE_ENV_PROXY: '1',
    HTTP_PROXY: proxy,
    http_proxy: proxy,
    HTTPS_PROXY: proxy,
    https_proxy: proxy,
    NO_PROXY: direct,
    no_proxy: direct,
    FTP_PROXY: '',
    ftp_proxy: '',
    ALL_PROXY: '',
    all_proxy: '',
  };
}

// Variables that decide what runs or where it connects, and the ones the agent sets itself.
const reserved = /^(?:PATH|HOME|CI|TMPDIR|NODE_.*|LD_.*|PLAYWRIGHT_.*|EVIDGATE_.*|.*_PROXY)$/i;
const variableName = /^[A-Za-z_][A-Za-z0-9_]*$/;
const referencePrefix = 'secret:';

export type SecretEnvironment =
  | { readonly ok: true; readonly values: ReadonlyMap<string, SecretValue> }
  | { readonly ok: false; readonly code: 'secret_name_refused' | 'secret_name_collision' };

/** The test step finds `secret:api.token` in the variable `api_token`. */
export function secretEnvironment(secrets: ReadonlyMap<string, SecretValue>): SecretEnvironment {
  const values = new Map<string, SecretValue>();
  for (const [reference, value] of secrets) {
    const name = reference.slice(referencePrefix.length).replace(/[^A-Za-z0-9_]/g, '_');
    if (!variableName.test(name) || reserved.test(name)) {
      return { ok: false, code: 'secret_name_refused' };
    }
    if (values.has(name)) {
      return { ok: false, code: 'secret_name_collision' };
    }
    values.set(name, value);
  }
  return { ok: true, values };
}
