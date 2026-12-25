// The values the shared redactor must mask. Its registry only grows, and a long-running agent gets a new
// token every few minutes, so the passing ones are kept in a short window and the registry is rebuilt.
import { registerSecret, resetSecrets } from '@evidgate/cli/shared';

const lasting = new Set<string>();
let passing: string[] = [];
let inUse: string | undefined;
const passingLimit = 16;

/** A value that stays secret for as long as the process runs: the key and configured secrets. */
export function keepSecret(value: string): void {
  lasting.add(value);
  registerSecret(value);
}

/** The token in use. It stays masked however many passing values follow it. */
export function tokenSecret(value: string): void {
  inUse = value;
  passingSecret(value);
}

/** A short-lived credential: an assertion or a token. The most recent ones stay masked. */
export function passingSecret(value: string): void {
  passing.push(value);
  registerSecret(value);
  if (passing.length > passingLimit) {
    passing = passing.slice(-passingLimit / 2);
    resetSecrets();
    lasting.forEach(registerSecret);
    passing.forEach(registerSecret);
    registerSecret(inUse);
  }
}
