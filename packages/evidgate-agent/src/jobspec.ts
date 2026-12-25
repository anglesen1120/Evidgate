// The check a job's document passes before anything runs: the contract schema over its canonical form,
// then a frozen plan of typed operations. No member of a plan carries a command line.
import {
  canonicalizeJson,
  compileSchemaDocuments,
  contractSchemaTexts,
  type ContractValidationError,
} from '@evidgate/cli/shared';

export type PlanOperation =
  | {
      readonly stage: 'prepare';
      readonly operation: 'install_dependencies';
      readonly directory?: string;
    }
  | {
      readonly stage: 'execute';
      readonly operation: 'run_tests';
      readonly selectors: readonly string[];
    }
  | { readonly stage: 'collect'; readonly operation: 'collect_artifacts' }
  | { readonly stage: 'cleanup'; readonly operation: 'remove_run_data' };

export type ArtifactKind =
  | 'trace'
  | 'video'
  | 'screenshot'
  | 'raw_report'
  | 'dom_snapshot'
  | 'a11y_snapshot'
  | 'patch'
  | 'ui_hierarchy';

export interface JobPlan {
  readonly runNamespace: string;
  readonly sideEffecting: boolean;
  readonly repo: string;
  readonly commit: string;
  readonly suiteRevisionId: string;
  readonly appDigest: string;
  readonly environmentRevisionId: string;
  readonly engine: {
    readonly family: string;
    readonly version: string;
    readonly imageDigest: string;
  };
  readonly queueTimeoutS: number;
  readonly executionTimeoutS: number;
  readonly limits: {
    readonly memoryMb: number;
    readonly wallClockS: number;
    readonly cpuMs?: number;
  };
  /** `secret:<name>` references; never values. */
  readonly secretRefs: readonly string[];
  readonly artifactPolicy: {
    readonly allowPaths: readonly string[];
    readonly maxBytes: number;
    readonly kinds: readonly ArtifactKind[];
    readonly defaultSensitivity: 'normal' | 'sensitive';
  };
  /** In the order they run: prepare, execute, collect, cleanup. */
  readonly operations: readonly PlanOperation[];
}

export type JobSpecCheck =
  | { readonly ok: true; readonly plan: JobPlan }
  | { readonly ok: false; readonly errors: readonly ContractValidationError[] };

/** The shape the schema admits; read only after it has admitted the document. */
interface JobSpecDocument {
  readonly run_namespace: string;
  readonly side_effecting: boolean;
  readonly repo: string;
  readonly commit: string;
  readonly suite_revision_id: string;
  readonly app_digest: string;
  readonly environment_revision_id: string;
  readonly engine: {
    readonly family: string;
    readonly version: string;
    readonly image_digest: string;
  };
  readonly queue_timeout_s: number;
  readonly execution_timeout_s: number;
  readonly limits: {
    readonly memory_mb: number;
    readonly wall_clock_s: number;
    readonly cpu_ms?: number;
  };
  readonly secret_refs: readonly string[];
  readonly artifact_policy: {
    readonly allow_paths: readonly string[];
    readonly max_bytes: number;
    readonly kinds: readonly ArtifactKind[];
    readonly default_sensitivity: 'normal' | 'sensitive';
  };
  readonly prepare: readonly { readonly params: { readonly directory?: string } }[];
  readonly execute: readonly { readonly params: { readonly selectors: readonly string[] } }[];
  readonly collect: readonly unknown[];
  readonly cleanup: readonly unknown[];
}

const schemaKey = 'jobspec.v1';
let schema: ReturnType<typeof compileSchemaDocuments> | undefined;

function jobSpecSchema(): ReturnType<typeof compileSchemaDocuments> {
  if (schema === undefined) {
    const text = contractSchemaTexts[schemaKey];
    if (text === undefined) {
      throw new Error(`no embedded contract schema '${schemaKey}'`);
    }
    schema = compileSchemaDocuments(
      new Map([[schemaKey, { file: `embedded:${schemaKey}`, text }]]),
    );
  }
  return schema;
}

/** Checks a parsed `job_spec`. A value that has no canonical form is refused like any other. */
export function checkJobSpec(document: unknown): JobSpecCheck {
  let canonical: string;
  try {
    canonical = canonicalizeJson(document);
  } catch {
    return { ok: false, errors: [{ index: null, path: '', reason: 'invalid_json' }] };
  }
  // The byte cap is applied to the canonical text, the form the server stored and hashed.
  const { errors } = jobSpecSchema().validate(schemaKey, canonical);
  if (errors.length > 0) {
    return { ok: false, errors };
  }
  // A copy of its own, so the plan cannot change under whoever holds the claim's answer.
  return { ok: true, plan: freeze(toPlan(JSON.parse(canonical) as JobSpecDocument)) };
}

function toPlan(spec: JobSpecDocument): JobPlan {
  const { limits, artifact_policy: policy } = spec;
  return {
    runNamespace: spec.run_namespace,
    sideEffecting: spec.side_effecting,
    repo: spec.repo,
    commit: spec.commit,
    suiteRevisionId: spec.suite_revision_id,
    appDigest: spec.app_digest,
    environmentRevisionId: spec.environment_revision_id,
    engine: {
      family: spec.engine.family,
      version: spec.engine.version,
      imageDigest: spec.engine.image_digest,
    },
    queueTimeoutS: spec.queue_timeout_s,
    executionTimeoutS: spec.execution_timeout_s,
    limits: {
      memoryMb: limits.memory_mb,
      wallClockS: limits.wall_clock_s,
      ...(limits.cpu_ms === undefined ? {} : { cpuMs: limits.cpu_ms }),
    },
    secretRefs: spec.secret_refs,
    artifactPolicy: {
      allowPaths: policy.allow_paths,
      maxBytes: policy.max_bytes,
      kinds: policy.kinds,
      defaultSensitivity: policy.default_sensitivity,
    },
    operations: [
      ...spec.prepare.map(({ params }): PlanOperation => ({
        stage: 'prepare',
        operation: 'install_dependencies',
        ...(params.directory === undefined ? {} : { directory: params.directory }),
      })),
      ...spec.execute.map(({ params }): PlanOperation => ({
        stage: 'execute',
        operation: 'run_tests',
        selectors: params.selectors,
      })),
      ...spec.collect.map((): PlanOperation => ({
        stage: 'collect',
        operation: 'collect_artifacts',
      })),
      ...spec.cleanup.map((): PlanOperation => ({
        stage: 'cleanup',
        operation: 'remove_run_data',
      })),
    ],
  };
}

function freeze<T>(value: T): T {
  if (typeof value === 'object' && value !== null) {
    Object.values(value).forEach(freeze);
    Object.freeze(value);
  }
  return value;
}

const namespacePattern = /^run-[0-9a-f]{32}$/;

/** The run id the namespace `run-<32 hex>` stands for, or undefined for any other text. */
export function runIdOf(namespace: unknown): string | undefined {
  if (typeof namespace !== 'string' || !namespacePattern.test(namespace)) {
    return undefined;
  }
  const hex = namespace.slice('run-'.length);
  const parts = [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20)];
  return [...parts, hex.slice(20)].join('-');
}
