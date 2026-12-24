// Writes the files of a planned pull: each script first, the list last, so a directory whose
// list names a script never lacks its file. Each write is an atomic replace.
import { join } from 'node:path';

import { CliError } from '../errors.js';
import { writeGeneratedScript } from '../generate/writeScript.js';
import { writePrivateFileAtomic } from '../writePrivateFile.js';

import { scriptListName } from './scriptList.js';

import type { PullPlan } from './scriptPlan.js';

export interface PullOutcome {
  readonly pulled: number;
  readonly written: number;
  readonly unchanged: number;
  readonly noLongerApproved: readonly string[];
}

/** Applies the plan; `pulled` is the number of downloaded scripts the plan covers. */
export async function applyPull(
  directory: string,
  plan: PullPlan,
  pulled: number,
): Promise<PullOutcome> {
  for (const script of plan.writes) {
    await writeGeneratedScript(directory, script.scriptId, script.content);
  }
  if (plan.listText !== undefined) {
    try {
      await writePrivateFileAtomic(join(directory, scriptListName), plan.listText);
    } catch {
      throw new CliError(`cannot write ${scriptListName}`, { code: 'write_failed' });
    }
  }
  return {
    pulled,
    written: plan.writes.length,
    unchanged: plan.unchanged,
    noLongerApproved: plan.noLongerApproved,
  };
}
