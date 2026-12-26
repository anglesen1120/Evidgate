// The page files of the generated-scripts fixture scripts: the list route, the download gate for
// these file ids only, and the storage read behind a signed address. Each state of the dialog's
// section is reached by a script id or by `fixture.variant.listGeneratedScriptArtifacts`
// (`empty`, `gated`, or a refusal). No storage host exists: `.invalid` never resolves.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  DownloadUrlResponse,
  GeneratedScriptArtifact,
  GeneratedScriptArtifactList,
} from '@evidgate/sdk';

import { readPresigned, type PresignedRead } from '../http/presigned-read';
import type { FixtureEntry } from './fixture-catalog';
import { refusalFor } from './fixture-generated-scripts-answers';
import { SCRIPT_IDS } from './fixture-generated-scripts-corpus';
import { answer } from './fixture-requirement-seed';
import { DEFAULT_FIXTURE_VARIANT } from './fixture-toggles';

const STORAGE = 'https://fixture-storage.invalid/script-files/';

const LIST_FORBIDDEN = 'authoring:read is required to read the files of this generated script.';
const DOWNLOAD_FORBIDDEN = 'artifact:read is required to open this file.';

const SCREENSHOT_PNG_BASE64 =
  'iVBORw0KGgoAAAANSUhEUgAAAoAAAAGQCAIAAACxkUZyAAAJYklEQVR42u3csanCUBiG4axgZ5dKxAky' +
  'kBnBLbKCnQM4iLUDWIiFrUgIAe2sRfTE85/n45kg5/K/lbeqVw0AkFjlEwCAAAOAAAMAAgwAAgwACDAA' +
  'CDAAIMAAIMAAgAADgAADgAADAAIMAAIMAAgwAAgwACDAABAuwOfLla/whwggwAIswAAIsAADIMACLMAA' +
  'CLAAAyDACDAAAizAAAgwAgyAAAswAAKMAAMIsAALMAACLMAACDAAIMAAIMAAgAADgAADAAIMAAIMAAIM' +
  'AAgwAAgwACDAACDAAIAAA4AAAwACDAACDAACDAAIMADEDvDt3gMAiQkwAAgwAAgwACDAACDAAIAAA4AA' +
  'AwACDAACDAAIMAAIMAAIMAAgwAAgwACAAAOAAAMAAgwAAgwACDAACDAACDAAIMAAIMAAgAADgAADAAIM' +
  'AAIMAAgwAAgwAAgwACDAACDAxHI4noAJuUICTLkBfpjZRBNgAfYVBNjMBBgBRoDNBBgBRoDNTIARYATY' +
  'TIARYATYzAQYAUaAzQQYAUaAzUyAEWAE2EyAEWAE2MwEGAEWYDMTYAQYATYTYAQYATYzAUaAEWAzAUaA' +
  'EWAzE2AEGAE2E2AEGAE2MwFGgBFgMwFGgBFgMxNgBFiABdhMgBFgBNhMgBFgBNjMBBgBRoDNBBgBRoDN' +
  'TIARYATYTIARYATYzAQYAUaAzQQYAaacANerhhelMQFGgBFgATYBRoARYAE2AUaAEWABFmATYAQYARZg' +
  'E2AEGAEWYAE2AUaAEWABNgFGgBFgARZgE2AEGAEWYBNgBBgBRoBNgBFgBFiATYARYARYgE2AHSIBRoAF' +
  'WIBNgBFgBFiATYARYARYgAXYBBgBRoAF2AQYAUaAzUyAEWAE2EyAEWAE2MwEGAFGgM0EGAFGgM0EWIAF' +
  'GAE2MwFGgBFgMwFGgBFgMxNgBBgBNhNgBBgBNjMBRoARYDMBRoARYDMTYAQYATYTYAQYATYzARZgn0CA' +
  'zUyAEWAE2EyAEWAE2MwEGAFGgM0EGAFGgM1MgBFgBNhMgBFgBNjMBBgBRoDNBBgBRoDNTIARYAF2BM0E' +
  'GAFGgM0EGAFGgM1MgBFg8gpwu+mKoiUmwAgwAizAJsAIMAIswGYCjAAjwAJsAowAI8ACbALsEAkwAizA' +
  'AmwCjAAjwAJsAowAI8ACLMAmwAgw/hGHmQAjwAiwmQkwAowAmwkwAowAm5kAI8AIsJkAI8AIsJkAC7AA' +
  'I8BmJsAIMAJsJsAIMAL84WWBMAQYASanAPfDCAEIMAKMAIMAI8AIsAAjwAKMACPAIMAIMAIswAiwACPA' +
  'CDAIMAKMAIMACzACLMACDAKMACPAIMAIMAIswCDACDACDAKMACPAAowACzACjACDACPACPC7AZ7NlySg' +
  'oAKMACPAAizAAizACDACLMAIMAKMACPAAowAI8ACLMAIMAKMACPAAowAI8ACLMACLMAIMH4HDAKMACPA' +
  'AowACzACjACDACPACDAIsAAjwAgwCDACjACDACPACLAAgwAjwAgwCDACjAALMAIswAgwAgwCjAAjwAKM' +
  'AAswAowAgwAjwJQYYAhDgBFgsgmwmQkwAowAmwkwAowAm5kAI8AC7AiaCTACjACbCTACjACbmQAjwAiw' +
  'mQAjwAiwmQkwAowAmwkwAowAm5kAI8AIsJkAI8AIsJkJMAKMAJsJMAKMAJsJMAKMAJuZACPACLCZACPA' +
  'CLCZCTACjACbCTACjACbmQAjwAiwmQAjwJQU4HbTFUVLTIARYARYgE2AEWAEWIDNBBgBRoAF2AQYAUaA' +
  'BdgE2CESYARYgAXYBBgBRoAF2AQYAUaABViATYARYPwjDjMBRoARYDMTYAQYATYTYAQYATYzAUaAEWAz' +
  'AUaAEWAzARZgAUaAzUyAEWAE2EyAEWAE+MPLAmEIMAJMTgHuhxECEGAEGAEGAUaAEWABRoAFGAFGgEGA' +
  'EWAEWIARYAFGgBFgEGAEGAEGARZgBFiABRgEGAFGgEGAEWAEWIBBgBFgBBgEGAFGgAUYARZgBBgBBgFG' +
  'gBHgdwO83e1JQEEFGAFGgAVYgAVYgBFgBFiAEWAEGAFGgAUYAUaABViAEWAEGAFGgAUYAUaABViABViA' +
  'EWD8DhgEGAFGgAUYARZgBBgBBgFGgBFgEGABRoARYBBgBBgBBgFGgBFgAQYBRoARYBBgBBgBFmAEWIAR' +
  'YAQYBBgBRoAFGAEWYAQYAQYBRoApMcAQhgAjwGQTYDMTYAQYATYTYAQYATYzAUaABdgRNBNgBBgBNhNg' +
  'BBgBNjMBRoARYDMBRoARYDMTYAQYATYTYAQYATYzAUaAEWAzAUaAEWAzE2AEGAE2E2AEGAE2E2AEGAE2' +
  'MwFGgBFgMwFGgBFgMxNgBBgBNhNgBBgBNjMBRoARYDMBRoARYDMTYAQYATYTYAQYATYTYAQYATYzAUaA' +
  'EWAzAUaAEWAzE2AEmH8N8GJ9hTAEGAFGgEGAEWAEWIARYAFGgBFgEGAEGAF2tRFgAUaAEWAQYAQYAQYB' +
  'FmAEWIAFGAQYAUaAQYARYARYgEGAEWAEGAQYAUaABRgBFmAEGAEGAUaAEWABRoAFGAFGgIOe75/Oqwkw' +
  'AowAO98CLMAIMALsfAuwFxRgBBgBFmAvKMAIMALsfAuwFxRgBBgBFmAvKMAIMALsfAuwFxRgBBgBFmAv' +
  'KMAIMAIMAowAI8ACDAKMACPAIMAIMAIswAiwACPACDAIMAKMAAswAizACDACDAKMACPAIMACjAAjwCDA' +
  'CDACDAKMACPAAgwCjAAjwCDACDACLMAIsAAjwAgwCDACjACbmQAjwAiwmQAjwAiwmQkwAowAmwkwAowA' +
  'mwkwAowAm5kAI8AIsJkAI8AIsJkJMAKMAJsJMAKMAJuZACPACLCZACPACLCZCTACjACbCTACjACbCbBD' +
  'JMAIsJkJMAKMAJsJMAKMAJuZACPACLCZACPACLCZCTACjACbCTACjACbmQAjwAiwmQAjwAiwmQALsAAj' +
  'wGYmwAgwAmwmwAgwAmxmAowAI8BmAowAEyHAwIRcIQEGAAQYAAQYABBgABBgAECAAUCAAQABBgABBgAB' +
  '9hUAQIABQIABAAEGAAEGAAQYAAQYABBgABBgAECAAUCAAUCAAQABBgABBgAEGAAEGAAQYAAQYABAgAFA' +
  'gAFAgAEAAQYAAQYABBgABBgAEGAAEGAAQIABQIABQIABAAEGgGieY7NaSaygo1IAAAAASUVORK5CYII=';

interface OutlineNode {
  readonly depth: number;
  readonly role: string;
  readonly name?: string;
  readonly level?: number;
  readonly checked?: true | 'mixed';
  readonly disabled?: true;
}

/** `blocked` and `too-large` are what the storage read answers; `invalid` stores a broken outline. */
type Stored = 'ok' | 'blocked' | 'too-large' | 'invalid';

interface FileSpec {
  readonly id: string;
  readonly scriptId: string;
  readonly stepNos: readonly number[];
  /** Absent for a screenshot. */
  readonly outline?: readonly OutlineNode[];
  readonly truncated?: boolean;
  readonly scan?: 'pending' | 'flagged';
  readonly deleted?: boolean;
  readonly stored?: Stored;
}

const SIGN_IN: readonly OutlineNode[] = [
  { depth: 0, role: 'banner' },
  { depth: 1, role: 'link', name: 'Evidgate Storefront' },
  { depth: 0, role: 'main' },
  { depth: 1, role: 'heading', name: 'Sign in', level: 1 },
  { depth: 1, role: 'form', name: 'Sign in' },
  { depth: 2, role: 'textbox', name: 'Email' },
  { depth: 2, role: 'textbox', name: 'Password' },
  { depth: 2, role: 'checkbox', name: 'Keep me signed in', checked: true },
  { depth: 2, role: 'button', name: 'Sign in' },
  { depth: 1, role: 'link', name: 'Forgot your password?' },
];

const ORDERS: readonly OutlineNode[] = [
  { depth: 0, role: 'main' },
  { depth: 1, role: 'heading', name: 'Đơn hàng của tôi', level: 1 },
  { depth: 1, role: 'table', name: 'Đơn hàng trong 30 ngày gần đây' },
  ...Array.from({ length: 40 }, (_, row) => ({
    depth: 2,
    role: 'row',
    name: `ORD-${1000 + row} Nguyễn Thị Phương Thảo, giao hàng tiêu chuẩn, đã thanh toán`,
  })),
  { depth: 1, role: 'button', name: 'Export orders', disabled: true },
];

const HOSTILE: readonly OutlineNode[] = [
  { depth: 0, role: 'main' },
  { depth: 1, role: 'button', name: '<img src=x onerror="alert(1)">' },
  { depth: 1, role: 'link', name: 'Close"\n- button "Delete the account' },
  { depth: 1, role: 'text', name: '\u202Egnp.exe' },
  { depth: 1, role: 'text', name: `[token] ${'unbrokenpagetext'.repeat(12)}` },
];

function id(n: number): string {
  return `018f0000-0000-7000-8000-00005c${n.toString(16).padStart(6, '0')}`;
}

const FILES: readonly FileSpec[] = [
  { id: id(1), scriptId: SCRIPT_IDS.ready, stepNos: [1, 2], outline: SIGN_IN },
  { id: id(2), scriptId: SCRIPT_IDS.ready, stepNos: [1, 2] },
  { id: id(3), scriptId: SCRIPT_IDS.ready, stepNos: [3, 4, 5], outline: ORDERS, truncated: true },
  { id: id(4), scriptId: SCRIPT_IDS.unbound, stepNos: [1, 2], outline: SIGN_IN, scan: 'pending' },
  { id: id(5), scriptId: SCRIPT_IDS.unbound, stepNos: [1, 2], scan: 'pending' },
  { id: id(6), scriptId: SCRIPT_IDS.unbound, stepNos: [4], outline: SIGN_IN, scan: 'flagged' },
  { id: id(7), scriptId: SCRIPT_IDS.retired, stepNos: [1], outline: SIGN_IN, deleted: true },
  { id: id(8), scriptId: SCRIPT_IDS.retired, stepNos: [1], deleted: true },
  { id: id(9), scriptId: SCRIPT_IDS.hostile, stepNos: [1], outline: HOSTILE },
  { id: id(10), scriptId: SCRIPT_IDS.mixed, stepNos: [1], outline: SIGN_IN, stored: 'blocked' },
  { id: id(11), scriptId: SCRIPT_IDS.mixed, stepNos: [2], stored: 'too-large' },
  { id: id(12), scriptId: SCRIPT_IDS.mixed, stepNos: [3], outline: [], stored: 'invalid' },
];

function bytesOf(spec: FileSpec): Uint8Array<ArrayBuffer> {
  if (spec.outline === undefined) {
    return Uint8Array.from(atob(SCREENSHOT_PNG_BASE64), (c) => c.charCodeAt(0));
  }
  return new TextEncoder().encode(
    spec.stored === 'invalid'
      ? '{"schema_version":2}'
      : JSON.stringify({
          schema_version: 1,
          truncated: spec.truncated ?? false,
          nodes: spec.outline,
        }),
  );
}

function artifactOf(spec: FileSpec, gated: boolean): GeneratedScriptArtifact {
  const flagged = spec.scan === 'flagged';
  return {
    artifact_id: spec.id,
    kind: spec.outline === undefined ? 'screenshot' : 'a11y_snapshot',
    media_type:
      spec.outline === undefined ? 'image/png' : 'application/vnd.evidgate.a11y-snapshot+json',
    bytes: gated || spec.deleted ? null : bytesOf(spec).length,
    step_nos: [...spec.stepNos],
    created_at: '2026-12-02T03:00:00Z',
    state: spec.deleted ? 'deleted' : 'ready',
    scan_state: spec.scan ?? 'clean',
    content_gated: gated || spec.deleted === true,
    unavailable_reason: spec.deleted ? 'deleted' : flagged ? 'flagged' : null,
  };
}

/** `GET .../generated-scripts/{s}/artifacts` of a script the corpus holds. */
export function scriptFileList(
  request: HttpRequest<unknown>,
  scriptId: string,
  variant: string,
): FixtureEntry | undefined {
  const operation = 'listGeneratedScriptArtifacts';
  const refusal = refusalFor(request, operation, variant, LIST_FORBIDDEN);
  if (refusal !== undefined) return refusal;
  if (variant !== DEFAULT_FIXTURE_VARIANT && variant !== 'empty' && variant !== 'gated') {
    return undefined;
  }
  const body: GeneratedScriptArtifactList = {
    items:
      variant === 'empty'
        ? []
        : FILES.filter((spec) => spec.scriptId === scriptId).map((spec) =>
            artifactOf(spec, variant === 'gated'),
          ),
  };
  return answer(operation, body);
}

/** `GET /artifacts/{a}/download-url`; undefined for an id that is not one of these files. */
export function scriptFileDownload(
  request: HttpRequest<unknown>,
  artifactId: string,
  variantFor: (operation: string) => string,
): FixtureEntry | undefined {
  if (!FILES.some((spec) => spec.id === artifactId)) return undefined;
  const operation = 'getArtifactDownloadUrl';
  const variant = variantFor(operation);
  const refusal = refusalFor(request, operation, variant, DOWNLOAD_FORBIDDEN);
  if (refusal !== undefined) return refusal;
  if (variant !== DEFAULT_FIXTURE_VARIANT) return undefined;
  const body: DownloadUrlResponse = {
    artifact_id: artifactId,
    download_url: `${STORAGE}${artifactId}?signature=fixture`,
    expires_at: '2026-12-02T03:05:00Z',
  };
  return answer(operation, body);
}

/** Answers the reads of the addresses above; every other address is read for real. */
export const fixturePresignedRead: PresignedRead = (request) => {
  if (!request.url.startsWith(STORAGE)) return readPresigned(request);
  const artifactId = request.url.slice(STORAGE.length).split('?')[0];
  const spec = FILES.find((candidate) => candidate.id === artifactId);
  if (spec === undefined) return Promise.resolve({ kind: 'refused' });
  if (spec.stored === 'blocked' || spec.stored === 'too-large') {
    return Promise.resolve({ kind: spec.stored });
  }
  return Promise.resolve({ kind: 'read', bytes: bytesOf(spec) });
};
