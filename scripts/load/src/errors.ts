/** A refusal the operator can fix (arguments, fixture, token variable): nothing was sent. */
export class Refusal extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'Refusal';
  }
}

export type Step = 'token exchange' | 'manifest upload' | 'run create' | 'finalize' | 'probe';

/** A request that failed: which step, for which tenant. The cause says why. */
export class StepFailure extends Error {
  constructor(step: Step, tenant: string, cause: unknown) {
    super(`${step} (tenant ${tenant})`, { cause });
    this.name = 'StepFailure';
  }
}

export async function atStep<T>(step: Step, tenant: string, work: () => Promise<T>): Promise<T> {
  try {
    return await work();
  } catch (error) {
    throw new StepFailure(step, tenant, error);
  }
}
