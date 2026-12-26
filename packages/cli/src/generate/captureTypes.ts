// The shapes shared by the page capture, the upload of what it took and the command's output.

/** The closed `capture` object of the generation context: what the server lets this run keep. */
export interface CaptureAllowance {
  readonly a11y_snapshot: boolean;
  readonly screenshot: boolean;
  readonly max_files: number;
  readonly max_screenshots: number;
}

/** The two kinds a script may own (a `dom_snapshot` is never captured). */
export type EvidenceKind = 'a11y_snapshot' | 'screenshot';

/** One file to store under the script: bytes taken on a page and the steps bound on it. */
export interface CapturedFile {
  readonly kind: EvidenceKind;
  readonly bytes: Buffer;
  /** Ascending, distinct step numbers (the server takes 1..200). */
  readonly stepNos: readonly number[];
}

/** What a run took, restricted to the steps that ended bound. */
export interface CaptureOutcome {
  readonly files: readonly CapturedFile[];
  /** Pages whose capture failed, timed out or was not safe to keep. */
  readonly unavailable: number;
  /** Screenshot states not taken because the session already had its share. */
  readonly overLimit: number;
}

/** The most files a script keeps and the most screenshots one session takes. */
export const MAX_SCRIPT_FILES = 20;
export const MAX_SESSION_SCREENSHOTS = 10;
