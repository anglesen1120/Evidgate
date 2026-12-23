// The Playwright process gets an allow-listed environment, never a filtered copy, and no token
// there or over IPC. Not a sandbox: test code runs as the developer and can read what that
// account can. What a test needs beyond this list belongs in the Playwright config's `env`.
import { delegationEnvName, delegationEnvValue } from '../uploadDelegation.js';

/** Passed through when the parent has them. */
export const passedThroughEnv: readonly string[] = [
  'PATH',
  'HOME',
  'USERPROFILE',
  'LANG',
  'LC_ALL',
  // Without it Playwright's compile cache lands in the shared `/tmp`.
  'TMPDIR',
  'PLAYWRIGHT_BROWSERS_PATH',
  'DISPLAY',
  'WAYLAND_DISPLAY',
];

/** Without these Windows can neither start a process nor launch a browser. */
const windowsEnv: readonly string[] = [
  'SystemRoot',
  'SystemDrive',
  'TEMP',
  'TMP',
  'LOCALAPPDATA',
  'APPDATA',
  'ProgramFiles',
  'ProgramData',
];

export interface ChildRunSettings {
  readonly apiUrl: string;
  readonly project: string;
  readonly spoolDir: string;
  readonly targetEnv: string;
  /** The reporter writes the spool, so it needs the same cap this command reads with. */
  readonly spoolMaxBytes: number;
  /** Absent while only listing the tests: there is no run yet and nothing to upload. */
  readonly runId?: string;
}

export function buildChildEnv(
  parent: Readonly<Record<string, string | undefined>>,
  settings: ChildRunSettings,
  platform: NodeJS.Platform = process.platform,
): Record<string, string> {
  const env: Record<string, string> = {};
  const names = platform === 'win32' ? [...passedThroughEnv, ...windowsEnv] : passedThroughEnv;
  for (const name of [...names, 'EVIDGATE_ATTACHMENT_DIRS']) {
    const value = parent[name];
    if (value !== undefined) env[name] = value;
  }
  env['EVIDGATE_API_URL'] = settings.apiUrl;
  env['EVIDGATE_PROJECT'] = settings.project;
  env['EVIDGATE_SPOOL_DIR'] = settings.spoolDir;
  env['EVIDGATE_TARGET_ENV'] = settings.targetEnv;
  env['EVIDGATE_SPOOL_MAX_BYTES'] = String(settings.spoolMaxBytes);
  if (settings.runId !== undefined) {
    env['EVIDGATE_RUN_ID'] = settings.runId;
    env[delegationEnvName] = delegationEnvValue;
  }
  return env;
}
