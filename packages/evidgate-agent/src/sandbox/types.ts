// What runs a checked job inside containers, and what that needs from the agent's configuration and from
// a container runtime. `EngineRunner` is the whole surface the command of the agent will use.
import type { JobPlan } from '../jobspec.js';
import type { SecretValue } from '../secrets.js';

export type SetupPhase =
  'repository' | 'image' | 'engine' | 'workspace' | 'network' | 'checkout' | 'install' | 'test';

export type LimitName =
  'wall_clock' | 'execution_time' | 'cpu_time' | 'memory' | 'processes' | 'workspace_size';

export type EngineResult =
  | { readonly kind: 'finished'; readonly exitCode: number }
  | {
      readonly kind: 'setup_failed';
      readonly phase: SetupPhase;
      /** From a closed set; holds nothing a job or a server chose. */
      readonly code: string;
      /** Set for a version mismatch. `found` is checked to look like a version. */
      readonly versions?: { readonly expected: string; readonly found: string };
    }
  | { readonly kind: 'limit'; readonly limit: LimitName }
  | { readonly kind: 'aborted' };

/** One job's directory on the agent's host. */
export interface Workspace {
  readonly jobId: string;
  /** Mounted into the job's containers. The agent never follows a link inside it. */
  readonly directory: string;
  /** Says a container may still have it mounted: `dispose` then only moves it aside. */
  abandon(): void;
  /** Removes the directory, or moves it aside when that fails. It never rejects. */
  dispose(): Promise<void>;
}

/** What a run left on the host: the workspace path and how the container steps ended. */
export interface RunFinished {
  readonly workspaceDirectory: string;
  readonly result: EngineResult;
}

/** One job's host directories that are not its workspace: the raw spool and the outbound copy. */
export interface JobDirectories {
  readonly jobId: string;
  /** Mounted into the job's test container as /spool; job code can write here. */
  readonly spoolDirectory: string;
  /** The agent-private copy delivery sends from; removed or kept once the job ends. */
  readonly outboundDirectory: string;
  /**
   * Removes the raw spool always; removes the outbound copy, or moves it under `unsent/` when
   * `keep` is set, and keeps at most `maxUnsent` there, oldest removed.
   */
  release(options: {
    readonly keep: boolean;
    readonly epoch: number;
    /** A container may still write the spool: it is moved aside, never walked. */
    readonly spoolInUse?: boolean;
  }): Promise<void>;
}

/** Oldest kept outbound copies beyond this many are removed. */
export const maxUnsent = 20;

export interface EngineRunInput {
  readonly plan: JobPlan;
  /** The producer id the reporter records the run under. */
  readonly producerId: string;
  readonly workspace: Workspace;
  /** By reference, exactly the ones the plan names. */
  readonly secrets: ReadonlyMap<string, SecretValue>;
  /**
   * Where the reporter writes; the caller creates and owns it. The job's code can write there, so
   * whoever reads it must not follow links.
   */
  readonly spoolDirectory: string;
  readonly signal: AbortSignal;
  /** When the whole job must be over; the plan's execution timeout when absent. */
  readonly executionLimitMs?: number;
}

export interface EngineRunner {
  /** Resolves when every container and network of the job is gone. */
  run(input: EngineRunInput): Promise<EngineResult>;
}

export type RuntimeName = 'docker' | 'podman';

export interface CommandOptions {
  /** Written to the command's standard input, which is closed afterwards. */
  readonly input?: string;
  /** Ends the command; the result then has `code` -1. */
  readonly signal?: AbortSignal;
  readonly timeoutMs?: number;
  /** The command's output is thrown away instead of being kept. */
  readonly discardOutput?: boolean;
}

export interface CommandResult {
  /** The exit code, or -1 when the command was ended or could not start. */
  readonly code: number;
  /** Standard output, cut at a fixed size; empty with `discardOutput`. */
  readonly stdout: string;
}

/** The `docker` or `podman` command line, called with an argument array and never through a shell. */
export interface ContainerRuntime {
  readonly name: RuntimeName;
  run(args: readonly string[], options?: CommandOptions): Promise<CommandResult>;
}

/** One address a job may reach through its proxy. */
export interface Endpoint {
  /** A host name or an IPv4 address, lower case. */
  readonly host: string;
  readonly port: number;
  /** Whether it may resolve to an address of a private network. */
  readonly private: boolean;
}

export interface RepositoryEntry extends Endpoint {
  /** The address as a job's document names it, without a trailing slash. */
  readonly url: string;
  /** The name of the configured secret that holds the access token. */
  readonly secret?: string;
  /** The user name sent with the token. */
  readonly username: string;
  /** Absolute path to a PEM file with the certificate authority of a server that has a private one. */
  readonly caFile?: string;
}

export interface RegistryEntry extends Endpoint {
  readonly url: string;
  /** Absolute path to a PEM file with the certificate authority of a server that has a private one. */
  readonly caFile?: string;
}

export interface SandboxConfig {
  readonly runtime: RuntimeName;
  readonly workspaceRoot: string;
  /** `name@sha256:<digest>`. */
  readonly proxyImage: string;
  /** Image name without tag or digest, by engine family. */
  readonly engines: ReadonlyMap<string, string>;
  /** By `RepositoryEntry.url`. */
  readonly repositories: ReadonlyMap<string, RepositoryEntry>;
  readonly registry: RegistryEntry;
  readonly egress: readonly Endpoint[];
  readonly limits: {
    /** Processes and threads per container. */
    readonly pids: number;
    /** Workspace and spool together. */
    readonly workspaceMb: number;
    /** Processor cores a container may use at once. */
    readonly cpus: number;
    /** The most memory a container gets, whatever the job asks for. */
    readonly memoryMb: number;
  };
}
