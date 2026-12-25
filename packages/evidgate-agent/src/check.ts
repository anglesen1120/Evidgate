// `evidgate-agent check`: read the configuration, sign in once and resolve every configured secret,
// and when the file configures a sandbox, ask whether this host can hold it. It never claims a job.
import { CliError, formatCliError, redact } from '@evidgate/cli/shared';

import { loadEnrolmentKey } from './assertion.js';
import { createAgentClient } from './client.js';
import { systemClock } from './clock.js';
import { loadConfig } from './config.js';
import { createLog } from './log.js';
import { hostFacts, preflightSandbox } from './sandbox/start.js';
import { resolveSecrets } from './secrets.js';
import { createSession, errorCode } from './session.js';

export interface CheckOptions {
  readonly configPath: string;
  readonly env: NodeJS.ProcessEnv;
  readonly stdout: (text: string) => void;
  readonly stderr: (text: string) => void;
}

/** Exit code 0 when the agent is ready, 3 with the reason on stderr when it is not. */
export async function check(options: CheckOptions): Promise<number> {
  const log = createLog(options.stderr);
  try {
    const config = await loadConfig(options.configPath);
    const key = await loadEnrolmentKey(config.keyFile, log);
    const session = createSession({
      client: createAgentClient(config.apiUrl),
      identityId: config.identityId,
      key,
      clock: systemClock(),
    });
    const reply = await session.signIn(new AbortController().signal);
    if (reply.response?.status !== 200) {
      const status = reply.response?.status;
      throw new CliError(
        status === undefined ? 'the server cannot be reached' : `the server answered ${status}`,
        { code: errorCode(reply.error) ?? 'sign_in_unavailable' },
      );
    }
    const secrets = await resolveSecrets(
      [...config.secrets.keys()].map((name) => `secret:${name}`),
      { sources: config.secrets, env: options.env, log },
    );
    if (!secrets.ok) {
      const detail = secrets.detail === undefined ? '' : `: ${secrets.detail}`;
      throw new CliError(`${secrets.ref} cannot be resolved (${secrets.problem})${detail}`, {
        code: 'secret_unavailable',
      });
    }
    if (config.sandbox !== undefined) {
      await preflightSandbox(config.sandbox, hostFacts(options.env));
    }
    const sandbox = config.sandbox === undefined ? '' : '; this host can hold the sandbox';
    options.stdout(
      redact(
        `signed in to ${config.apiUrl}; ${secrets.values.size} secret(s) resolved${sandbox}\n`,
      ),
    );
    return 0;
  } catch (error) {
    const known = error instanceof CliError ? error : internalError(error);
    options.stderr(`${redact(formatCliError(known))}\n`);
    return 3;
  }
}

function internalError(error: unknown): CliError {
  const message = error instanceof Error ? error.message : 'unexpected failure';
  return new CliError(message, { code: 'internal_error' });
}
