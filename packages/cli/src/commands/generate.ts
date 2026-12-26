// `evidgate generate` — resolves the approved case and environment on the server, explores
// the environment in a local headless browser to bind each step, emits one Playwright spec
// under `--out` and registers it as a draft. Every flag is validated before the network.
// The command carries the project API token (`EVIDGATE_API_TOKEN`) as a bearer; no ingest
// token exchange happens. Each route is called once (`policy: 'none'`), so a failed register
// never retries and leaves the already-written file on disk. Where the server allows it, the
// masked outlines (and opted-in screenshots) of the bound pages are then stored under the
// script; a failure there is counted and changes neither the script nor the exit code.
// Output carries ids, counts, closed reasons and the file path only: no step text, page
// content, locator value, URL path, server message or token.
import { setTimeout as delay } from 'node:timers/promises';

import {
  getScriptGenerationContext,
  registerGeneratedScript,
  type RegisterGeneratedScriptRequest,
} from '@evidgate/sdk';

import type { ExchangeDeps } from '../auth/exchange.js';
import { callApi } from '../callApi.js';
import { createApiClient } from '../client.js';
import { CliError } from '../errors.js';
import { ExitCode } from '../exitCodes.js';
import { bindSteps, toStepBinding } from '../generate/binding.js';
import { loadPlaywright, type Playwright } from '../generate/playwrightHost.js';
import {
  runGenerate,
  type GenerateRunDeps,
  type GenerateRunResult,
} from '../generate/runGenerate.js';
import { openExplorationSession } from '../generate/session.js';
import { uploadEvidence } from '../generate/uploadEvidence.js';
import { serverErrorFromResponse, transportError } from '../serverError.js';

import { flagValue, requiredFlag, uuidPattern } from './eventsSendArgs.js';
import { usageError } from './eventsSendErrors.js';

import type { ResolvedConfig } from '../config.js';
import type { Io } from '../redact.js';

import type { CommandContext, CommandDefinition, ParsedValues } from './index.js';

const environmentKeyPattern = /^[a-z0-9][a-z0-9_-]{0,63}$/;
const controlOrFormat = /[\p{Cc}\p{Cf}]/u;

interface GenerateFlags {
  readonly caseId: string;
  readonly environmentKey: string;
  readonly seedPath?: string;
  readonly outDir: string;
}

function pathFlag(value: string, flag: string): string {
  if (value.length === 0 || controlOrFormat.test(value)) {
    throw usageError(`--${flag} must be a non-empty path`);
  }
  return value;
}

function parseFlags(values: ParsedValues): GenerateFlags {
  const caseId = requiredFlag(values, 'case');
  if (!uuidPattern.test(caseId)) {
    throw usageError('--case must be a UUID');
  }
  const environmentKey = requiredFlag(values, 'env');
  if (!environmentKeyPattern.test(environmentKey)) {
    throw usageError('--env must be an environment key');
  }
  const rawSeed = flagValue(values, 'seed');
  const seedPath = rawSeed === undefined ? undefined : pathFlag(rawSeed, 'seed');
  const outDir = pathFlag(requiredFlag(values, 'out'), 'out');
  return {
    caseId: caseId.toLowerCase(),
    environmentKey,
    ...(seedPath === undefined ? {} : { seedPath }),
    outDir,
  };
}

function responseData(
  result: { readonly data?: unknown; readonly error?: unknown; readonly response?: Response },
  message: string,
): unknown {
  const response = result.response;
  if (response === undefined) {
    throw transportError(result.error);
  }
  if (!response.ok) {
    throw serverErrorFromResponse(result.error, response, {
      code: 'request_failed',
      message: `${message} (HTTP ${response.status})`,
    });
  }
  return result.data;
}

function buildDeps(
  config: ResolvedConfig,
  apiToken: string,
  transport: ExchangeDeps,
): GenerateRunDeps<Playwright> {
  const transportFetch = transport.fetch ?? fetch;
  const client = createApiClient(config, apiToken, transportFetch);
  const project = config.project;
  const callOptions = { policy: 'none' as const, deps: transport };
  const uploadDeps = {
    fetch: transportFetch,
    sleep: transport.sleep ?? ((milliseconds: number) => delay(milliseconds)),
    random: transport.random ?? Math.random,
    now: transport.now ?? Date.now,
  };
  return {
    getContext: async (body) => {
      const result = await callApi(
        (signal) => getScriptGenerationContext({ client, path: { p: project }, body, signal }),
        callOptions,
      );
      return responseData(result, 'the script generation context request failed');
    },
    loadPlaywright,
    openExplorationSession,
    bindSteps,
    toStepBinding,
    register: async (request: RegisterGeneratedScriptRequest, fingerprint: string) => {
      const result = await callApi(
        (signal) =>
          registerGeneratedScript({
            client,
            path: { p: project },
            headers: { 'Idempotency-Key': fingerprint },
            body: request,
            signal,
          }),
        callOptions,
      );
      return responseData(result, 'the script registration failed');
    },
    uploadEvidence: (scriptId, captured, maxFiles) =>
      uploadEvidence(
        { client, projectId: project, scriptId, deps: uploadDeps },
        captured,
        maxFiles,
      ),
  };
}

function writeOutput(io: Io, json: boolean, result: GenerateRunResult): void {
  const summary = {
    script_id: result.scriptId,
    state: result.state,
    content_hash: result.contentHash,
    file: result.file,
    bound: result.bound,
    unbound: result.unbound,
    not_applicable: result.notApplicable,
    evidence: result.evidence,
  };
  if (json) {
    io.stdout(`${JSON.stringify(summary)}\n`);
    return;
  }
  io.stdout(
    `script_id=${summary.script_id} state=${summary.state} content_hash=${summary.content_hash} ` +
      `file=${summary.file} bound=${summary.bound} unbound=${summary.unbound} ` +
      `not_applicable=${summary.not_applicable}\n`,
  );
  const { stored, skipped, failed, reasons } = summary.evidence;
  const why = Object.entries(reasons)
    .map(([reason, files]) => `${reason}:${files}`)
    .join(',');
  io.stdout(
    `evidence stored=${stored} skipped=${skipped} failed=${failed}` +
      `${why === '' ? '' : ` reasons=${why}`}\n`,
  );
}

async function runGenerateCommand(context: CommandContext): Promise<ExitCode> {
  const flags = parseFlags(context.values);
  const apiToken = context.config.apiToken;
  if (apiToken === undefined) {
    throw new CliError('missing configuration: EVIDGATE_API_TOKEN', { code: 'missing_config' });
  }
  if (!uuidPattern.test(context.config.project)) {
    throw usageError('--project / EVIDGATE_PROJECT must be a project UUID for generate');
  }
  const deps = buildDeps(context.config, apiToken, context.deps);
  const result = await runGenerate(
    {
      projectId: context.config.project,
      caseId: flags.caseId,
      environmentKey: flags.environmentKey,
      ...(flags.seedPath === undefined ? {} : { seedPath: flags.seedPath }),
      outDir: flags.outDir,
      cwd: process.cwd(),
    },
    deps,
  );
  writeOutput(context.io, context.config.json, result);
  return ExitCode.Ok;
}

export const generateCommand: CommandDefinition = {
  name: 'generate',
  summary: 'generate a Playwright script from an approved manual test case',
  // The command authenticates with the project API token only, not the producer token sources.
  requireToken: false,
  options: {
    case: { type: 'string', multiple: true },
    env: { type: 'string', multiple: true },
    seed: { type: 'string', multiple: true },
    out: { type: 'string', multiple: true },
  },
  run: runGenerateCommand,
};
