// What other customer-side programs reuse from this package. Nothing reachable from here may load a
// command, the TypeScript compiler or Playwright.
export { checkApiUrl } from './apiUrl.js';
export {
  attachmentRequestsDirectory,
  maxAttachmentRequestBytes,
  readAttachmentRequest,
  type AttachmentRequest,
} from './attachmentRequests.js';
export {
  createAttachmentUploader,
  type AttachmentUploader,
  type AttachmentUploadInput,
} from './attachmentUpload.js';
export type { OutlineBlock, OutlineLine, OutlineScope } from './outline/ariaOutline.js';
export { SNAPSHOT_ROLES, outlineDocument, type SnapshotTools } from './outline/ariaSnapshot.js';
export { createEnvelopeValidator } from './batchEnvelope.js';
export { maxBatchBytes, overheadBytes } from './batchLimits.js';
export type { Bearer } from './bearer.js';
export { errnoName, readFileBounded } from './boundedFile.js';
export { canonicalizeJson } from './canonical.js';
export { readBoundedText, ResponseReadError } from './boundedResponse.js';
export { createApiClient } from './client.js';
export { contractSchemaTexts } from './contracts.generated.js';
export { CliError, escapeControlCharacters, formatCliError } from './errors.js';
export { minDerivedFormLength, redact, redacted, registerSecret, resetSecrets } from './redact.js';
export { SendFailedError } from './sender.js';
export { backoffDelay, retryAfter } from './senderRetry.js';
export { finalizeProducer, type FinalizeStoppedBy } from './slotFinalize.js';
export {
  ProducerSpool,
  defaultSpoolMaxBytes,
  listProducers,
  openVerifiedFile,
  runDirBytes,
  type SpoolEvent,
} from './spool.js';
export { drainProducers, type DrainOptions } from './spoolDrain.js';
export { acquireSpoolLock } from './spoolLockAcquire.js';
export { releaseSpoolLock } from './spoolLockRelease.js';
export type { HeldSpoolLock } from './spoolLockTypes.js';
export { delegationEnvName, spoolDelegationValue } from './uploadDelegation.js';
export { UploadFailedError } from './uploadErrors.js';
export {
  artifactKindMaxBytes,
  artifactKinds,
  closeUploadFile,
  type ArtifactKind,
  type UploadFile,
} from './uploadPaths.js';
export { compileSchemaDocuments, type ContractValidationError } from './validate.js';
