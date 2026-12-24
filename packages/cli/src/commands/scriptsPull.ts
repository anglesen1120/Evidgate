// `evidgate scripts pull` — downloads the project's approved scripts into `--out` with the
// list that pins them. The project API token authenticates the read; every download is
// checked before anything is written. Output names script ids, file names and counts only.
import { createApiClient } from '../client.js';
import { CliError } from '../errors.js';
import { ExitCode } from '../exitCodes.js';
import { applyPull } from '../scripts/applyPull.js';
import {
  assertWithinLimit,
  downloadScripts,
  listApprovedScriptIds,
} from '../scripts/scriptDownload.js';
import { assertOutDirectory, planPull } from '../scripts/scriptPlan.js';
import { readScriptList } from '../scripts/scriptList.js';

import { requiredFlag, uuidPattern } from './eventsSendArgs.js';
import { usageError } from './eventsSendErrors.js';

import type { CommandContext, CommandDefinition, ParsedValues } from './index.js';
import type { Io } from '../redact.js';

const controlOrFormat = /[\p{Cc}\p{Cf}]/u;
// A script is at most 256 KiB; escaped inside one JSON answer it can exceed the 1 MiB default.
const responseCap = 2 * 1024 * 1024;

interface PullFlags {
  readonly outDir: string;
  readonly selected: readonly string[];
  readonly force: boolean;
}

function pathFlag(value: string, flag: string): string {
  if (value.length === 0 || controlOrFormat.test(value)) {
    throw usageError(`--${flag} must be a non-empty path`);
  }
  return value;
}

function selectedIds(values: ParsedValues): readonly string[] {
  const raw = values['script'];
  if (raw === undefined) return [];
  const entries = Array.isArray(raw) ? raw : [raw];
  const ids = new Set<string>();
  for (const entry of entries) {
    if (typeof entry !== 'string' || !uuidPattern.test(entry)) {
      throw usageError('--script must be a script UUID');
    }
    ids.add(entry.toLowerCase());
  }
  if (ids.size === 0) throw usageError('missing value for --script');
  assertWithinLimit(ids.size);
  return [...ids].sort();
}

function forceFlag(values: ParsedValues): boolean {
  const raw = values['force'];
  if (raw === undefined || raw === false) return false;
  if (raw === true) return true;
  if (Array.isArray(raw) && raw.length === 1 && raw[0] === true) return true;
  throw usageError('--force may be given only once');
}

function parseFlags(values: ParsedValues): PullFlags {
  const outDir = pathFlag(requiredFlag(values, 'out'), 'out');
  return { outDir, selected: selectedIds(values), force: forceFlag(values) };
}

function writeOutput(
  io: Io,
  json: boolean,
  outcome: {
    readonly pulled: number;
    readonly written: number;
    readonly unchanged: number;
    readonly noLongerApproved: readonly string[];
  },
): void {
  if (json) {
    io.stdout(
      `${JSON.stringify({
        pulled: outcome.pulled,
        written: outcome.written,
        unchanged: outcome.unchanged,
        no_longer_approved: outcome.noLongerApproved,
      })}\n`,
    );
    return;
  }
  for (const file of outcome.noLongerApproved) {
    io.stdout(`no_longer_approved file=${file}\n`);
  }
  io.stdout(
    `pulled=${outcome.pulled} written=${outcome.written} unchanged=${outcome.unchanged} ` +
      `no_longer_approved=${outcome.noLongerApproved.length}\n`,
  );
}

async function runScriptsPull(context: CommandContext): Promise<ExitCode> {
  const flags = parseFlags(context.values);
  const apiToken = context.config.apiToken;
  if (apiToken === undefined) {
    throw new CliError('missing configuration: EVIDGATE_API_TOKEN', { code: 'missing_config' });
  }
  const projectId = context.config.project;
  if (!uuidPattern.test(projectId)) {
    throw usageError('--project / EVIDGATE_PROJECT must be a project UUID for scripts pull');
  }
  const directory = await assertOutDirectory(flags.outDir);
  const existing = await readScriptList(directory);
  const client = createApiClient(
    context.config,
    apiToken,
    context.deps.fetch ?? fetch,
    responseCap,
  );
  const api = { client, projectId: projectId.toLowerCase(), deps: context.deps };
  const selected = flags.selected.length > 0;
  const ids = selected ? flags.selected : await listApprovedScriptIds(api);
  const downloaded = await downloadScripts(api, ids);
  const plan = await planPull(directory, existing, downloaded, selected, flags.force);
  const outcome = await applyPull(directory, plan, downloaded.length);
  writeOutput(context.io, context.config.json, outcome);
  return ExitCode.Ok;
}

// Replays are safe: every request is a GET.
export const scriptsPullCommand: CommandDefinition = {
  name: 'scripts pull',
  summary: 'download the approved Playwright scripts and their list',
  requireToken: false,
  options: {
    out: { type: 'string', multiple: true },
    script: { type: 'string', multiple: true },
    force: { type: 'boolean', multiple: true },
  },
  run: runScriptsPull,
};
