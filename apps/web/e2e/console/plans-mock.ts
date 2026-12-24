// The plan catalog, support grants and one organization's assignment behind the operator API fake.
// Codes, labels, ids and numbers are synthetic.

export const ORG = '00000000-0000-4000-8000-0000000000a1';
const OPERATOR = '00000000-0000-4000-8000-00000000a001';
const BASE = '/internal/operator';
const NONE = '00000000-0000-0000-0000-000000000000';

export type PlanEndpoint =
  'planList' | 'planHistory' | 'planPublish' | 'planGrants' | 'planAssignment' | 'planAssign';

export function planEndpoint(method: string, path: string): PlanEndpoint | null {
  const rest = path.slice(BASE.length);
  if (rest === '/plans') return method === 'GET' ? 'planList' : null;
  if (/^\/plans\/[^/]+$/.test(rest)) return method === 'PUT' ? 'planPublish' : 'planHistory';
  if (rest === '/support-grants/mine') return 'planGrants';
  if (/^\/orgs\/[^/]+\/plan-assignment$/.test(rest)) {
    return method === 'PUT' ? 'planAssign' : 'planAssignment';
  }
  return null;
}

export const isPlans = (endpoint: string): endpoint is PlanEndpoint => endpoint.startsWith('plan');

interface Revision {
  readonly code: string;
  readonly revision: number;
  readonly results: number;
  readonly credit: number;
  readonly label: string;
  readonly at: string;
}

const id = (revision: Revision): string => {
  const code = [...revision.code].reduce((sum, char) => sum + char.charCodeAt(0), 0);
  return `00000000-0000-7000-8000-${String(code * 1000 + revision.revision).padStart(12, '0')}`;
};

const revision = (
  code: string,
  number: number,
  results: number,
  credit: number,
  at = '2030-01-08T09:00:00Z',
): Revision => ({
  code,
  revision: number,
  results,
  credit,
  label: `Example ${code.replace('example-', '')}`,
  at,
});

const limits = (plan: Revision): object[] => [
  { metric: 'results', unit: 'result', period: 'month', limit: plan.results },
  { metric: 'ai_credit', unit: 'micro_credit', period: 'month', limit: plan.credit },
];

const wire = (plan: Revision): object => ({
  id: id(plan),
  code: plan.code,
  revision: plan.revision,
  label: plan.label,
  limits: limits(plan),
  published_by: OPERATOR,
  published_at: plan.at,
});

export interface PlanRequest {
  readonly path: string;
  readonly ifMatch: string | undefined;
  readonly body: () => unknown;
}

export interface PlanReply {
  readonly status: number;
  readonly body: object;
  readonly etag?: string;
}

export class PlanMock {
  plans: Revision[] = [
    revision('example-starter', 1, 1_000, 1_000_000, '2030-01-04T11:00:00Z'),
    revision('example-team', 1, 3_000, 3_000_000, '2030-01-02T08:00:00Z'),
    revision('example-team', 2, 4_000, 4_000_000, '2030-01-05T10:00:00Z'),
    revision('example-team', 3, 5_000, 5_000_000, '2030-01-10T09:00:00Z'),
  ];
  /** When the one support grant ends; `null` means the operator holds none. */
  grantExpiresAt: string | null = '2030-01-12T18:00:00Z';
  /** The plan the organization holds, as `code`; `null` means none was assigned. */
  assigned: string | null = 'example-team';
  usage = { results: 1_200, credit: 1_200_000, ownCap: null as number | null };
  private assignmentSeq = 1;
  private assignedAt = '2030-01-09T10:00:00Z';

  private newest(code: string): Revision | undefined {
    return this.plans.filter((plan) => plan.code === code).at(-1);
  }

  private get catalog(): Revision[] {
    const codes = [...new Set(this.plans.map((plan) => plan.code))].sort();
    return codes.flatMap((code) => this.newest(code) ?? []);
  }

  private get assignmentEtag(): string {
    const seq = String(this.assignmentSeq).padStart(12, '0');
    return this.assigned === null ? `"${NONE}"` : `"00000000-0000-7000-9000-${seq}"`;
  }

  /** Someone else publishes, so the revision this page holds goes stale. */
  supersede(code: string, results: number): void {
    const held = this.newest(code);
    if (held) {
      const next = revision(code, held.revision + 1, results, held.credit, '2030-01-12T13:55:00Z');
      this.plans.push(next);
    }
  }

  clear(): void {
    this.plans = [];
    this.assigned = null;
  }

  /** `null` answers a command whose `If-Match` is stale. */
  answer(endpoint: PlanEndpoint, request: PlanRequest, now: string): PlanReply | null {
    const code = decodeURIComponent(request.path.split('/').at(-1) ?? '');
    switch (endpoint) {
      case 'planList':
        return page(this.catalog.map(wire));
      case 'planHistory':
        return page(
          this.plans
            .filter((plan) => plan.code === code)
            .map(wire)
            .reverse(),
        );
      case 'planPublish':
        return this.publish(code, request, now);
      case 'planGrants':
        return page(this.grantExpiresAt === null ? [] : [this.grant(this.grantExpiresAt)]);
      case 'planAssignment':
        return { status: 200, body: this.assignment(), etag: this.assignmentEtag };
      case 'planAssign':
        return this.assign(request, now);
    }
  }

  private publish(code: string, request: PlanRequest, now: string): PlanReply | null {
    const held = this.newest(code);
    if (request.ifMatch !== `"${held ? id(held) : NONE}"`) return null;
    const sent = request.body() as { label: string; limits: { limit: number }[] };
    const [results, credit] = sent.limits.map((line) => line.limit);
    const number = (held?.revision ?? 0) + 1;
    const next = { ...revision(code, number, results ?? 0, credit ?? 0, now), label: sent.label };
    this.plans.push(next);
    return { status: 200, body: wire(next) };
  }

  private assign(request: PlanRequest, now: string): PlanReply | null {
    if (request.ifMatch !== this.assignmentEtag) return null;
    const sent = request.body() as { plan_revision_id: string };
    const chosen = this.plans.find((plan) => id(plan) === sent.plan_revision_id);
    if (!chosen) return null;
    this.assigned = chosen.code;
    this.assignedAt = now;
    this.assignmentSeq += 1;
    const body = {
      id: this.assignmentEtag.replaceAll('"', ''),
      plan_revision_id: id(chosen),
      limits: limits(chosen),
      effective_at: now,
      support_grant_id: '00000000-0000-7000-8000-00000000e001',
      previous_plan_revision_id: null,
    };
    return { status: 200, body };
  }

  private grant(expiresAt: string): object {
    return {
      id: '00000000-0000-7000-8000-00000000e001',
      org_id: ORG,
      operator_user_id: OPERATOR,
      scopes: ['billing:write'],
      project_ids: [],
      reason: 'Example ticket',
      state: 'approved',
      approved_by: OPERATOR,
      approved_at: '2030-01-12T13:00:00Z',
      expires_at: expiresAt,
      revoked_at: null,
      created_at: '2030-01-12T12:00:00Z',
    };
  }

  private assignment(): object {
    const held = this.assigned === null ? undefined : this.newest(this.assigned);
    const { results, credit, ownCap } = this.usage;
    return {
      status: held ? 'assigned' : 'unassigned',
      id: held ? this.assignmentEtag.replaceAll('"', '') : null,
      plan_revision_id: held ? id(held) : null,
      plan_code: held?.code ?? null,
      plan_revision: held?.revision ?? null,
      label: held?.label ?? null,
      effective_at: held ? this.assignedAt : null,
      period: '2030-01',
      usage: [
        {
          metric: 'results',
          unit: 'result',
          plan_limit: held?.results ?? null,
          own_cap: ownCap,
          used: results,
        },
        {
          metric: 'ai_credit',
          unit: 'micro_credit',
          plan_limit: held?.credit ?? null,
          own_cap: null,
          used: credit,
        },
      ],
    };
  }
}

function page(items: readonly object[]): PlanReply {
  return { status: 200, body: { items, next_cursor: null } };
}
