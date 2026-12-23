#!/usr/bin/env node
// The API host serves the operator console and must send the same policy as the customer origin.
// The policy is computed from app-origin-csp.json here, at build time, so the host holds no
// directive list of its own: it only replaces `{nonce}` per response.
import { writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

import { buildCsp, generateNonce } from './csp.mjs';

const nonce = generateNonce();
writeFileSync(
  fileURLToPath(new URL('../projects/console/dist/browser/csp-template.txt', import.meta.url)),
  buildCsp({ nonce }).replaceAll(nonce, () => '{nonce}'),
);
