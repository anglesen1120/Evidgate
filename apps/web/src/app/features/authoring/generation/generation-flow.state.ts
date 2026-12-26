// The state of the generation input flow and what each reset returns it to. The run note lives
// here and nowhere else: never a URL, browser storage or a log.
import type { GenerationCreateResponse, GenerationEstimateResponse } from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';
import type { Blocking, DocumentSource, OutputKind } from './generation-models';
import type { GenerationLocale } from './generation-messages';
import type { ProfileCatalogue, ProfileChoice } from './generation-profile';
import { NO_REQUIREMENT_PICKS } from './generation-requirements.feature';

export interface FlowConfig {
  readonly projectId?: string;
  readonly locale?: GenerationLocale;
  readonly canGenerate?: boolean;
  readonly narrow?: boolean;
}

export interface FlowState {
  readonly projectId: string | null;
  readonly locale: GenerationLocale;
  readonly canGenerate: boolean;
  readonly narrow: boolean;
  readonly requirement: string;
  readonly document: DocumentSource | null;
  readonly attachmentPending: boolean;
  /** The one intake an upload may have: the server refuses a second one for the same file. */
  readonly documentIntake: {
    readonly artifactId: string;
    readonly nodeId: string;
    readonly intakeId: string;
  } | null;
  /** The upload whose text extraction the server rejected. */
  readonly extraction: { readonly artifactId: string; readonly code: string | null } | null;
  readonly featureNodeId: string | null;
  readonly outputKind: OutputKind;
  readonly selectedItemIds: readonly string[];
  /** `null` runs the platform default prompt. */
  readonly profile: ProfileChoice | null;
  /** As typed; one run only. */
  readonly runNote: string;
  /** The last profile catalogue the selector read, used to invalidate a choice. */
  readonly catalogue: ProfileCatalogue | null;
  readonly intakeId: string | null;
  readonly intakeSignature: string | null;
  readonly estimate: GenerationEstimateResponse | null;
  readonly estimateSignature: string | null;
  readonly confirmedSignature: string | null;
  readonly preparing: boolean;
  readonly submitting: boolean;
  readonly refusal: { readonly signature: string; readonly blocking: Blocking } | null;
  readonly submission: GenerationCreateResponse | null;
  readonly lastError: ApiError | null;
}

export const EMPTY_STATE: FlowState = {
  projectId: null,
  locale: 'vi',
  canGenerate: true,
  narrow: false,
  requirement: '',
  document: null,
  attachmentPending: false,
  documentIntake: null,
  extraction: null,
  featureNodeId: null,
  outputKind: 'checklist',
  selectedItemIds: [],
  profile: null,
  runNote: '',
  catalogue: null,
  intakeId: null,
  intakeSignature: null,
  estimate: null,
  estimateSignature: null,
  confirmedSignature: null,
  preparing: false,
  submitting: false,
  refusal: null,
  submission: null,
  lastError: null,
};

export const CLEARED_PREP = {
  estimate: null,
  estimateSignature: null,
  confirmedSignature: null,
  refusal: null,
  lastError: null,
  preparing: false,
  submission: null,
} as const;

export const CLEARED_INPUT = {
  ...CLEARED_PREP,
  ...NO_REQUIREMENT_PICKS,
  requirement: '',
  document: null,
  attachmentPending: false,
  documentIntake: null,
  extraction: null,
  featureNodeId: null,
  outputKind: 'checklist' as const,
  selectedItemIds: [],
  profile: null,
  runNote: '',
  catalogue: null,
  intakeId: null,
  intakeSignature: null,
  submitting: false,
};
