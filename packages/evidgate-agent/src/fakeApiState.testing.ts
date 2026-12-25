// The shapes and running state of the test double: what a spec scripts, what the double records and
// what the HTTP handler changes. Kept apart from the server and its handler so both can use it.
import type { KeyObject } from 'node:crypto';

import type { AgentOperation, ContractCheck } from './fakeApiContract.testing.js';
import type { Clock } from './clock.js';

export const tokenLifeMs = 15 * 60_000;
export const defaultLeaseMs = 10_000;
export const defaultHeartbeatMs = 2_000;
export const defaultPoolId = '0192f0c1-0000-7000-8000-00000000a001';

/** What a spec scripts as the next answer of a route instead of the server's own behaviour. */
export type Answer =
  | {
      readonly kind: 'reply';
      readonly status: number;
      readonly body?: unknown;
      readonly headers?: Readonly<Record<string, string>>;
      /** A deliberately off-contract answer, for a spec about the client's refusal of one. */
      readonly offContract?: boolean;
    }
  | {
      readonly kind: 'error';
      readonly status: number;
      readonly code: string;
      readonly message?: string;
      readonly retryAfter?: string;
      readonly requestId?: string;
    }
  | { readonly kind: 'gateway'; readonly status: 502 | 503 | 504 }
  | { readonly kind: 'lostAfterProcessing' }
  /** Processed, then the headers and the start of a 200 body are sent and the socket is dropped. */
  | { readonly kind: 'truncate' }
  /** Never answered and never processed; time goes on meanwhile. */
  | { readonly kind: 'hang' }
  | { readonly kind: 'destroy' };

export interface RecordedRequest {
  readonly operation: AgentOperation | 'unknown';
  readonly method: string;
  readonly path: string;
  readonly idempotencyKey?: string;
  readonly authorization?: string;
  readonly body?: unknown;
  readonly at: number;
  status?: number;
}

export interface LeaseView {
  readonly jobId: string;
  readonly leaseId: string;
  readonly epoch: number;
  readonly expiresAt: number;
  readonly finished: boolean;
}

export interface DoubleOptions {
  /** The identity the enrolment key belongs to. */
  readonly identityId: string;
  readonly publicKey: KeyObject;
  /** Wall time source; the fake clock keeps the server's `Date` consistent with `expires_at`. */
  readonly clock?: Clock;
  readonly leaseMs?: number;
  readonly heartbeatMs?: number;
  readonly poolId?: string;
}

export interface ProbeResult {
  readonly status: number;
  readonly body: unknown;
  /** Contract violations this one probe caused; deliberately bad probes do not fail the spec. */
  readonly violations: readonly string[];
}

export interface ProbeInit {
  readonly headers?: Readonly<Record<string, string>>;
  readonly body?: string;
}

export interface FakeApi {
  readonly url: string;
  readonly requests: readonly RecordedRequest[];
  readonly violations: readonly string[];
  readonly contract: ContractCheck;
  /** A `fetch` that marks the double busy while a request is on the wire. */
  readonly fetch: typeof fetch;
  busy(): boolean;
  /** Queue a job the next claim hands out; an off-contract spec is delivered as the server sent it. */
  enqueue(spec: unknown, options?: { readonly offContractSpec?: boolean }): void;
  scriptClaim(answer: Answer, times?: number): void;
  scriptHeartbeat(answer: Answer, times?: number): void;
  scriptToken(answer: Answer, times?: number): void;
  /** Every later answer of the identity is 401 `identity_revoked`. */
  revokeIdentity(): void;
  claims(): readonly RecordedRequest[];
  heartbeats(): readonly RecordedRequest[];
  tokens(): readonly RecordedRequest[];
  /** The bearer tokens the double has issued, in order. */
  issuedTokens(): readonly string[];
  lease(jobId: string): LeaseView | undefined;
  /** Sends a raw request outside the agent's client; violations are returned, not collected. */
  probe(method: string, path: string, init?: ProbeInit): Promise<ProbeResult>;
  /** Stops the server; throws when the client broke the contract at any point. */
  close(): Promise<void>;
}

export interface Job {
  readonly jobId: string;
  readonly spec: unknown;
  readonly offContractSpec: boolean;
  epoch: number;
  finished: boolean;
  lease?: LeaseState;
}

export interface LeaseState {
  readonly leaseId: string;
  readonly epoch: number;
  expiresAt: number;
}

export type ReplyPlan =
  | {
      readonly kind: 'reply';
      readonly status: number;
      readonly body?: unknown;
      readonly headers?: Readonly<Record<string, string>>;
      readonly offContract?: boolean;
    }
  | { readonly kind: 'gateway'; readonly status: 502 | 503 | 504 }
  | { readonly kind: 'destroy' };

/** Everything one running double knows; the HTTP handler reads and changes it. */
export interface DoubleState {
  readonly options: DoubleOptions;
  readonly requests: RecordedRequest[];
  readonly violations: string[];
  readonly jobs: Map<string, Job>;
  readonly waiting: Job[];
  readonly tokens: Map<string, { readonly expiresAt: number }>;
  readonly usedJtis: Set<string>;
  readonly replays: Map<string, { readonly body: unknown; readonly offContract: boolean }>;
  readonly probes: Map<string, string[]>;
  readonly claimScripts: Answer[];
  readonly heartbeatScripts: Answer[];
  readonly tokenScripts: Answer[];
  readonly leaseMs: number;
  readonly heartbeatMs: number;
  readonly poolId: string;
  identityRevoked: boolean;
  serving: number;
  clientPending: number;
  hung: number;
}

export function createState(options: DoubleOptions): DoubleState {
  return {
    options,
    requests: [],
    violations: [],
    jobs: new Map(),
    waiting: [],
    tokens: new Map(),
    usedJtis: new Set(),
    replays: new Map(),
    probes: new Map(),
    claimScripts: [],
    heartbeatScripts: [],
    tokenScripts: [],
    leaseMs: options.leaseMs ?? defaultLeaseMs,
    heartbeatMs: options.heartbeatMs ?? defaultHeartbeatMs,
    poolId: options.poolId ?? defaultPoolId,
    identityRevoked: false,
    serving: 0,
    clientPending: 0,
    hung: 0,
  };
}

export function nowOf(state: DoubleState): number {
  return state.options.clock?.wall() ?? Date.now();
}
