// The reporter `evidgate run` adds with `--add-reporter`, next to whatever the developer's
// config lists. A second Evidgate reporter in one process would fight over the spool, so when
// the config already has one this one stays silent and theirs records the run.
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const reporterPackage = '@evidgate/playwright-reporter';

/** The Playwright reporter hooks the Evidgate reporter implements. */
interface ReporterHooks {
  onBegin?(config: unknown, suite: unknown): unknown;
  onTestBegin?(test: unknown, result: unknown): unknown;
  onTestEnd?(test: unknown, result: unknown): unknown;
  onEnd?(result: unknown): unknown;
  printsToStdio?(): boolean;
}

/** Whether the merged config already names the Evidgate reporter. */
function configured(config: unknown, reporterPath: string): boolean {
  if (typeof config !== 'object' || config === null || !('reporter' in config)) return false;
  const { reporter } = config;
  if (!Array.isArray(reporter)) return false;
  return reporter.some((entry: unknown) => {
    const name: unknown = Array.isArray(entry) ? entry[0] : entry;
    return name === reporterPackage || name === reporterPath;
  });
}

/** Wraps the installed reporter class; loaded inside the Playwright process by the shim. */
export function createLocalReporter(
  Reporter: new () => ReporterHooks,
  reporterPath: string,
): new () => ReporterHooks {
  return class LocalReporter implements ReporterHooks {
    private inner: ReporterHooks | undefined;

    onBegin(config: unknown, suite: unknown): unknown {
      if (configured(config, reporterPath)) return undefined;
      this.inner = new Reporter();
      return this.inner.onBegin?.(config, suite);
    }

    onTestBegin(test: unknown, result: unknown): unknown {
      return this.inner?.onTestBegin?.(test, result);
    }

    onTestEnd(test: unknown, result: unknown): unknown {
      return this.inner?.onTestEnd?.(test, result);
    }

    onEnd(result: unknown): unknown {
      return this.inner?.onEnd?.(result);
    }

    printsToStdio(): boolean {
      return false;
    }
  };
}

/** Writes the module Playwright loads, into a directory this command owns and removes. */
export async function writeReporterShim(directory: string, reporterPath: string): Promise<string> {
  const path = join(directory, 'evidgate-local-reporter.mjs');
  const self = JSON.stringify(import.meta.url);
  const installed = JSON.stringify(pathToFileURL(reporterPath).href);
  await writeFile(
    path,
    `import Reporter from ${installed};\n` +
      `import { createLocalReporter } from ${self};\n` +
      `export default createLocalReporter(Reporter, ${JSON.stringify(reporterPath)});\n`,
    { mode: 0o600 },
  );
  return path;
}
