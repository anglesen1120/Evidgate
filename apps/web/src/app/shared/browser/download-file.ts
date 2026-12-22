/** The URL outlives the click for slow browser downloads, but not its owning view. */
const REVOKE_AFTER_MS = 30_000;

export interface DownloadableFile {
  readonly blob: Blob;
  readonly filename: string;
}

/** Keep the object URL alive long enough for Safari and Firefox to start the download. */
export function downloadBlobFile(
  document: Document,
  file: DownloadableFile,
  signal?: AbortSignal,
): void {
  signal?.throwIfAborted();
  const url = URL.createObjectURL(file.blob);
  const link = document.createElement('a');
  const revoke = (): void => {
    clearTimeout(timer);
    signal?.removeEventListener('abort', revoke);
    URL.revokeObjectURL(url);
  };
  const timer = setTimeout(revoke, REVOKE_AFTER_MS);
  signal?.addEventListener('abort', revoke, { once: true });
  link.href = url;
  link.download = file.filename;
  link.hidden = true;
  document.body.append(link);
  try {
    link.click();
  } finally {
    link.remove();
  }
}
