// `--script` picks spec files by the marker line `// evidgate.script: <uuid>`: one spelling,
// one per file, near the top. A file that carries it twice, or two files that carry the same
// id, are refused rather than guessed between.
import { open } from 'node:fs/promises';

import { CliError } from '../errors.js';

export const scriptMarkerLines = 20;
const headBytes = 64 * 1024;
const marker =
  /^\/\/ evidgate\.script: ([0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12})[ \t]*$/;

function invalid(message: string): CliError {
  return new CliError(message, {
    code: 'script_not_selected',
    hint: `a script file carries one line '// evidgate.script: <uuid>' in its first ${scriptMarkerLines}`,
  });
}

/** Every script id a marker line of `text` names, lower-cased, within the first `lines` lines. */
export function markerIds(text: string, lines?: number): string[] {
  return text
    .replace(/^\uFEFF/, '')
    .split(/\r?\n/, lines)
    .flatMap((line) => marker.exec(line)?.[1]?.toLowerCase() ?? []);
}

/** The script id in the head of one spec file, lower-cased, or `undefined`. */
export function readScriptMarker(head: string, file: string): string | undefined {
  const found = markerIds(head, scriptMarkerLines);
  if (found.length > 1) throw invalid(`'${file}' carries more than one script marker`);
  return found[0];
}

export async function readHead(path: string): Promise<string> {
  const handle = await open(path, 'r');
  try {
    const buffer = Buffer.alloc(headBytes);
    const { bytesRead } = await handle.read(buffer, 0, headBytes, 0);
    return buffer.toString('utf8', 0, bytesRead);
  } finally {
    await handle.close();
  }
}

/** The files among `files` that carry one of the `scripts` ids; every id must match one. */
export async function selectScriptFiles(
  files: readonly string[],
  scripts: readonly string[],
  configPath: string,
): Promise<readonly string[]> {
  const wanted = new Set(scripts.map((id) => id.toLowerCase()));
  const byId = new Map<string, string>();
  for (const file of files) {
    const id = readScriptMarker(await readHead(file), file);
    if (id === undefined || !wanted.has(id)) continue;
    const other = byId.get(id);
    if (other !== undefined) throw invalid(`script ${id} is in both '${other}' and '${file}'`);
    byId.set(id, file);
  }
  const unmatched = [...wanted].filter((id) => !byId.has(id));
  if (unmatched.length > 0) {
    throw invalid(`no test file of '${configPath}' carries script ${unmatched.join(', ')}`);
  }
  return [...byId.values()];
}
