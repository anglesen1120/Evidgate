// `evidgate catalog push` — walks the customer tree locally, sends one content-idempotent
// registration request, and prints its report. `--dry-run` selects locally, needs no token,
// opens no connection and prints exactly the files and suites a real push would send. Every
// failure exits 3 (never 1 or 2), with a closed error code on stderr.
import { registerCases, type RegisterCasesRequest } from '@evidgate/sdk';

import type { ExchangeDeps } from '../auth/exchange.js';
import { getToken } from '../auth/getToken.js';
import { deleteCachedToken } from '../auth/tokenCache.js';
import { callApi } from '../callApi.js';
import { createApiClient } from '../client.js';
import type { ResolvedConfig } from '../config.js';
import { CliError, escapeControlCharacters } from '../errors.js';
import { ExitCode } from '../exitCodes.js';
import { maxCaseRegistrationBytes, maxCaseRegistrationResponseBytes } from '../requestCaps.js';
import { sanitizeServerText, serverErrorFromResponse, transportError } from '../serverError.js';

import {
  discoverCatalogPush,
  isRecord,
  suitesFileName,
  type CatalogPushDiscovery,
} from './catalogPushDiscovery.js';
import { flagValue } from './eventsSendArgs.js';
import { usageError } from './eventsSendErrors.js';

import type { CommandContext, CommandDefinition } from './index.js';

const dryRunCommitPlaceholder = '0000000';
const commitPattern = /^[0-9a-f]{7,64}$/;
const maxReportMessageLength = 200;
const maxReportPathLength = 1024;

interface CatalogPushEntry {
  readonly path: string;
  readonly result: string;
  readonly case_id: string | null;
  readonly code: string | null;
  readonly message: string | null;
}

interface CatalogPushCases {
  readonly entries: readonly CatalogPushEntry[];
  readonly registered: number;
  readonly renamed: number;
  readonly unchanged: number;
  readonly conflicts: number;
  readonly warnings: number;
  readonly missing: number;
  readonly reactivated: number;
  readonly revisions: number;
}

interface CatalogPushSuite {
  readonly slug: string;
  readonly suite_id: string;
  readonly suite_revision_id: string;
  readonly revision_no: number;
  readonly result: string;
  readonly warnings: readonly string[];
}

interface CatalogPushReport {
  readonly cases: CatalogPushCases;
  readonly suites: readonly CatalogPushSuite[];
}

interface PushOutcome {
  readonly report: CatalogPushReport;
  readonly raw: unknown;
}

const caseEntryResults: Readonly<Record<string, true>> = {
  registered: true,
  renamed: true,
  reactivated: true,
  unchanged: true,
  duplicate_case_id: true,
  id_source_conflict: true,
  warning: true,
};
const suiteResults: Readonly<Record<string, true>> = {
  created: true,
  updated: true,
  unchanged: true,
};
const conflictResults: Readonly<Record<string, true>> = {
  duplicate_case_id: true,
  id_source_conflict: true,
};

function validCommit(value: string): boolean {
  return commitPattern.test(value) && !/[\r\n]/.test(value);
}

function resolveCommit(
  values: CommandContext['values'],
  env: CommandContext['env'],
  dryRun: boolean,
): string | undefined {
  const explicit = flagValue(values, 'commit');
  if (explicit !== undefined) {
    const candidate = explicit.trim();
    if (!validCommit(candidate)) {
      throw usageError('--commit must be 7 to 64 lowercase hex characters');
    }
    return candidate;
  }
  const github = env['GITHUB_SHA']?.trim();
  const ci = env['CI_COMMIT_SHA']?.trim();
  const candidate = github !== undefined && github.length > 0 ? github : ci;
  if (candidate !== undefined && candidate.length > 0) {
    if (!validCommit(candidate)) {
      throw usageError('GITHUB_SHA or CI_COMMIT_SHA must be 7 to 64 lowercase hex characters');
    }
    return candidate;
  }
  if (!dryRun) {
    throw usageError('missing commit: pass --commit or set GITHUB_SHA or CI_COMMIT_SHA');
  }
  return undefined;
}

function buildRequest(discovery: CatalogPushDiscovery, commit: string): RegisterCasesRequest {
  return {
    commit_sha: commit,
    files: discovery.files.map((file) => ({ path: file.path, content: file.content })),
    ...(discovery.suitesManifest === undefined
      ? {}
      : { suites_manifest: discovery.suitesManifest }),
  };
}

function assertBodyWithinCap(body: RegisterCasesRequest): void {
  const bytes = Buffer.byteLength(JSON.stringify(body), 'utf8');
  if (bytes > maxCaseRegistrationBytes) {
    throw new CliError(
      `the catalog push request would be ${bytes} bytes, over the ${maxCaseRegistrationBytes}-byte cap`,
      { code: 'catalog_tree_refused' },
    );
  }
}

function utf8Bytes(text: string): number {
  return Buffer.byteLength(text, 'utf8');
}

function writeDryRun(
  io: CommandContext['io'],
  json: boolean,
  discovery: CatalogPushDiscovery,
): void {
  const files = discovery.files.map((file) => ({
    path: file.path,
    bytes: utf8Bytes(file.content),
  }));
  const suitesManifestBytes =
    discovery.suitesManifest === undefined ? 0 : utf8Bytes(discovery.suitesManifest);
  const bytes = files.reduce((sum, file) => sum + file.bytes, suitesManifestBytes);
  if (json) {
    io.stdout(
      `${JSON.stringify({
        dry_run: true,
        files,
        bytes,
        suites: discovery.suiteSlugs,
        ...(discovery.suitesManifest === undefined
          ? {}
          : { suites_manifest: { path: suitesFileName, bytes: suitesManifestBytes } }),
      })}\n`,
    );
    return;
  }
  io.stdout(`dry_run files=${files.length} bytes=${bytes} suites=${discovery.suiteSlugs.length}\n`);
  for (const file of files) {
    io.stdout(`file ${escapeControlCharacters(file.path)} bytes=${file.bytes}\n`);
  }
  if (discovery.suitesManifest !== undefined) {
    io.stdout(`suites_manifest ${suitesFileName} bytes=${suitesManifestBytes}\n`);
  }
  for (const slug of discovery.suiteSlugs) {
    io.stdout(`suite ${escapeControlCharacters(slug)}\n`);
  }
}

function readCaseEntry(raw: unknown): CatalogPushEntry {
  if (!isRecord(raw)) {
    throw invalidReport();
  }
  const path = raw['path'];
  const result = raw['result'];
  if (typeof path !== 'string' || typeof result !== 'string' || caseEntryResults[result] !== true) {
    throw invalidReport();
  }
  const caseId = raw['case_id'];
  const code = raw['code'];
  const message = raw['message'];
  if (
    (caseId !== undefined && caseId !== null && typeof caseId !== 'string') ||
    (code !== undefined && code !== null && typeof code !== 'string') ||
    (message !== undefined && message !== null && typeof message !== 'string')
  ) {
    throw invalidReport();
  }
  return {
    path,
    result,
    case_id: typeof caseId === 'string' ? caseId : null,
    code: typeof code === 'string' ? code : null,
    message: typeof message === 'string' ? message : null,
  };
}

function readCount(container: Record<string, unknown>, name: string): number {
  const value = container[name];
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 0) {
    throw invalidReport();
  }
  return value;
}

function readSuite(raw: unknown): CatalogPushSuite {
  if (!isRecord(raw)) {
    throw invalidReport();
  }
  const slug = raw['slug'];
  const suiteId = raw['suite_id'];
  const suiteRevisionId = raw['suite_revision_id'];
  const revisionNo = raw['revision_no'];
  const result = raw['result'];
  const warnings = raw['warnings'];
  if (
    typeof slug !== 'string' ||
    typeof suiteId !== 'string' ||
    typeof suiteRevisionId !== 'string' ||
    typeof revisionNo !== 'number' ||
    !Number.isInteger(revisionNo) ||
    revisionNo < 0 ||
    typeof result !== 'string' ||
    suiteResults[result] !== true ||
    !Array.isArray(warnings) ||
    !warnings.every((warning) => typeof warning === 'string')
  ) {
    throw invalidReport();
  }
  return {
    slug,
    suite_id: suiteId,
    suite_revision_id: suiteRevisionId,
    revision_no: revisionNo,
    result,
    warnings,
  };
}

function invalidReport(): CliError {
  return new CliError('the catalog push response was not valid', { code: 'request_failed' });
}

function readRegistrationReport(data: unknown): CatalogPushReport {
  if (!isRecord(data)) {
    throw invalidReport();
  }
  const casesRaw = data['cases'];
  if (!isRecord(casesRaw) || !Array.isArray(casesRaw['entries'])) {
    throw invalidReport();
  }
  const entries: CatalogPushEntry[] = [];
  for (const entry of casesRaw['entries']) {
    entries.push(readCaseEntry(entry));
  }
  const cases: CatalogPushCases = {
    entries,
    registered: readCount(casesRaw, 'registered'),
    renamed: readCount(casesRaw, 'renamed'),
    unchanged: readCount(casesRaw, 'unchanged'),
    conflicts: readCount(casesRaw, 'conflicts'),
    warnings: readCount(casesRaw, 'warnings'),
    missing: readCount(casesRaw, 'missing'),
    reactivated: readCount(casesRaw, 'reactivated'),
    revisions: readCount(casesRaw, 'revisions'),
  };
  const suitesRaw = data['suites'];
  if (!Array.isArray(suitesRaw)) {
    throw invalidReport();
  }
  const suites: CatalogPushSuite[] = [];
  for (const suite of suitesRaw) {
    suites.push(readSuite(suite));
  }
  return { cases, suites };
}

function safePath(value: string): string {
  return sanitizeServerText(value, maxReportPathLength);
}

function safeMessage(value: string): string {
  return sanitizeServerText(value, maxReportMessageLength);
}

function writeHumanReport(io: CommandContext['io'], report: CatalogPushReport): void {
  const { cases, suites } = report;
  io.stdout(
    `registered=${cases.registered} renamed=${cases.renamed} unchanged=${cases.unchanged} ` +
      `conflicts=${cases.conflicts} warnings=${cases.warnings} missing=${cases.missing} ` +
      `reactivated=${cases.reactivated} revisions=${cases.revisions} suites=${suites.length}\n`,
  );
  for (const entry of cases.entries) {
    const notable =
      entry.result === 'warning' ||
      entry.result === 'duplicate_case_id' ||
      entry.result === 'id_source_conflict';
    if (!notable) {
      continue;
    }
    const kind = conflictResults[entry.result] === true ? 'conflict' : entry.result;
    let line = `${kind} ${safePath(entry.path)} result=${entry.result}`;
    if (entry.code !== null) {
      line += ` code=${safeMessage(entry.code)}`;
    }
    if (entry.message !== null) {
      line += ` message=${safeMessage(entry.message)}`;
    }
    io.stdout(`${line}\n`);
  }
  for (const suite of suites) {
    io.stdout(
      `suite ${safeMessage(suite.slug)} ${suite.result} revision_no=${suite.revision_no} ` +
        `suite_id=${safeMessage(suite.suite_id)} suite_revision_id=${safeMessage(suite.suite_revision_id)}\n`,
    );
    for (const warning of suite.warnings) {
      io.stdout(`suite_warning ${safeMessage(suite.slug)} ${safeMessage(warning)}\n`);
    }
  }
}

async function pushRegistration(
  config: ResolvedConfig,
  token: string,
  body: RegisterCasesRequest,
  deps: ExchangeDeps,
): Promise<PushOutcome> {
  const client = createApiClient(
    config,
    token,
    deps.fetch ?? fetch,
    maxCaseRegistrationResponseBytes,
  );
  const result = await callApi(
    (signal) =>
      registerCases({
        client,
        path: { p: config.project },
        body,
        signal,
      }),
    { policy: 'replay-safe', deps },
  );
  const response = result.response;
  if (response === undefined) {
    throw transportError(result.error);
  }
  if (!response.ok) {
    if (response.status === 401) {
      // Best-effort: a refused bearer must not be reused by the next command.
      await deleteCachedToken(config).catch(() => undefined);
    }
    throw serverErrorFromResponse(result.error, response, {
      code: 'request_failed',
      message: `the catalog push failed (HTTP ${response.status})`,
    });
  }
  return { report: readRegistrationReport(result.data), raw: result.data };
}

export const catalogPushCommand: CommandDefinition = {
  name: 'catalog push',
  summary:
    'register CI tests/suites (--dry-run lists files; commits must be pushed in order; ' +
    'unchanged=identity unchanged, revisions=new content; ' +
    'token scopes: case:write, plus suite:write with suites)',
  // `--dry-run` never needs a token; a real push calls `getToken` after local discovery.
  requireToken: false,
  options: {
    root: { type: 'string', multiple: true },
    commit: { type: 'string', multiple: true },
    'dry-run': { type: 'boolean' },
  },
  run: async ({ config, io, env, values, deps }) => {
    const dryRun = values['dry-run'] === true;
    const rootFlag = flagValue(values, 'root');
    if (rootFlag !== undefined && rootFlag.length === 0) {
      throw usageError('--root must be a non-empty path');
    }
    const root = rootFlag ?? process.cwd();
    const commit = resolveCommit(values, env, dryRun);
    const discovery = await discoverCatalogPush(root);
    const commitForCap = commit ?? dryRunCommitPlaceholder;
    assertBodyWithinCap(buildRequest(discovery, commitForCap));
    if (dryRun) {
      writeDryRun(io, config.json, discovery);
      return ExitCode.Ok;
    }
    if (commit === undefined) {
      throw usageError('missing commit: pass --commit or set GITHUB_SHA or CI_COMMIT_SHA');
    }
    const { token } = await getToken(config, deps);
    const { report, raw } = await pushRegistration(
      config,
      token,
      buildRequest(discovery, commit),
      deps,
    );
    if (config.json) {
      io.stdout(`${JSON.stringify(raw)}\n`);
    } else {
      writeHumanReport(io, report);
    }
    if (report.cases.conflicts > 0) {
      throw new CliError(
        `the catalog push reported ${report.cases.conflicts} case conflict(s); see the report above`,
        { code: 'catalog_conflict' },
      );
    }
    return ExitCode.Ok;
  },
};
