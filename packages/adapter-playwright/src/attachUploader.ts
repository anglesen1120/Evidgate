// The one lazy `@evidgate/cli` load of a run: the uploader, or the state that makes every upload
// a skip. A failed import or an unresolvable configuration answers a NULL uploader plus the ONE
// warning the first attempt emits: the run keeps emitting every test result and stays spool-only.
import type { AttachmentUploader } from '@evidgate/cli';

import { errorCode } from './attachNames.js';
import type { CliModule, UploaderState } from './attachTypes.js';

export async function loadUploader(
  importCli: () => Promise<CliModule>,
  options: {
    readonly env: Readonly<Record<string, string | undefined>>;
    readonly dirs: readonly string[];
    readonly cwd: string;
  },
): Promise<UploaderState> {
  let cli: CliModule;
  try {
    cli = await importCli();
  } catch {
    // A broken install is not a configuration problem: the import's own error text (which
    // names module paths) is never forwarded.
    return {
      uploader: null,
      warning: {
        code: 'attachments_unavailable',
        message:
          'the attachment uploader is unavailable (@evidgate/cli could not be loaded); ' +
          'every attachment is skipped and the test results are kept',
      },
      emitted: false,
    };
  }
  try {
    const uploader: AttachmentUploader = cli.createAttachmentUploader(options);
    return { uploader, warning: undefined, emitted: false };
  } catch (error) {
    // The CLI's `missing_config`/`invalid_config` disables uploads for the whole run (one
    // warning), and the spool-only offline mode is unchanged. The code is forwarded, the
    // message is not.
    return {
      uploader: null,
      warning: {
        code: 'attachments_unconfigured',
        message:
          `attachment uploads are unconfigured (${errorCode(error)}); every attachment is ` +
          'skipped and the run stays spool-only',
      },
      emitted: false,
    };
  }
}
