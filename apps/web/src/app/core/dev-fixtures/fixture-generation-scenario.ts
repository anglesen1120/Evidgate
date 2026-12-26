// Generation runs made from requirements saved in this page session, and from the checklist items
// those runs produced: the drafts can be reviewed and accepted, and accepting links them to the
// requirement. Every other request is left to the static review corpus.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  ChecklistItemDto,
  GenerationAcceptedRef,
  GenerationDetailDto,
  GenerationOutputRef,
  ManualCaseDetailDto,
  RequirementDetailDto,
} from '@evidgate/sdk';
import detailSpecimen from '../../../../../../fixtures/web-api/authoring-generation-checklist-review-detail/input.json';
import { CHECKLIST_ITEMS } from './fixture-authoring-items';
import { findFixtureEntry, type FixtureEntry } from './fixture-catalog';
import { GeneratedCaseRegistry } from './fixture-generated-cases';
import { draftCase, draftItem, fixtureId } from './fixture-generation-drafts';
import { answer, pageOf } from './fixture-requirement-seed';
import { objectBody } from './fixture-requirements';
import { queryParameter } from './fixture-routes';

type VariantFor = (operation: string) => string;
type Head = (project: string, id: string) => RequirementDetailDto | undefined;
type LinkGenerated = (
  project: string,
  requirement: string,
  version: number,
  items: readonly string[],
) => void;

const GENERATIONS = /^\/projects\/([^/]+)\/authoring\/generations(?:\/([^/]+))?(\/accept)?$/;
const ITEMS = /^\/projects\/([^/]+)\/authoring\/checklist-items$/;
const CASE = /^\/projects\/([^/]+)\/authoring\/manual-cases\/([^/]+)$/;
const COST = 1_200_000;

interface Run {
  readonly project: string;
  detail: GenerationDetailDto;
  readonly items: ChecklistItemDto[];
  readonly cases: ManualCaseDetailDto[];
  /** Which requirement pin each draft item came from. */
  readonly origin: Map<string, string>;
}

/** What a request asks to generate from, when this session holds every source it names. */
type Source =
  | { action: 'checklist'; node: string; requirements: RequirementDetailDto[] }
  | { action: 'test_case'; items: ChecklistItemDto[] };

export class GenerationFixtureScenario {
  private readonly runs = new Map<string, Run>();
  private made = 0;

  constructor(
    private readonly head: Head,
    private readonly link: LinkGenerated,
    private readonly accepted = new GeneratedCaseRegistry(),
    private readonly featureTitle: (node: string) => string | undefined = () => undefined,
  ) {}

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const generation = GENERATIONS.exec(path);
    if (generation !== null) {
      const [, project = '', id, accept] = generation;
      return this.generation(request, project, id, accept !== undefined, variantFor);
    }
    if (request.method !== 'GET') return undefined;
    const items = ITEMS.exec(path);
    if (items !== null && variantFor('listChecklistItems') === 'ok') {
      return this.listItems(request, items[1] ?? '');
    }
    const found = CASE.exec(path);
    if (found !== null && variantFor('getManualCase') === 'ok')
      return this.readCase(found[2] ?? '');
    return undefined;
  }

  private generation(
    request: HttpRequest<unknown>,
    project: string,
    id: string | undefined,
    accept: boolean,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    if (request.method === 'POST' && !accept) {
      const estimate = id === 'estimate';
      if (id !== undefined && !estimate) return undefined;
      const operation = estimate ? 'estimateAuthoringGeneration' : 'createAuthoringGeneration';
      const source = this.source(project, objectBody(request));
      if (source === undefined || variantFor(operation) !== 'ok') return undefined;
      return estimate ? this.estimate(source) : this.create(project, source);
    }
    const run = id === undefined ? undefined : this.runs.get(id);
    if (run === undefined || run.project !== project) return undefined;
    if (accept) {
      return variantFor('acceptAuthoringGeneration') === 'ok'
        ? this.accept(request, run)
        : undefined;
    }
    if (request.method !== 'GET' || variantFor('getAuthoringGeneration') !== 'ok') return undefined;
    return answer('getAuthoringGeneration', run.detail, { etag: `"${run.detail.version}"` });
  }

  private source(project: string, body: Record<string, unknown>): Source | undefined {
    const texts = (value: unknown): string[] =>
      Array.isArray(value) ? value.filter((row): row is string => typeof row === 'string') : [];
    if (body['action'] === 'test_case') {
      const wanted = texts(body['checklist_item_ids']);
      const made = this.acceptedItems(project);
      // A selection of seeded items alone is the static corpus's to answer.
      if (!made.some((item) => wanted.includes(item.item_id))) return undefined;
      const known = [...CHECKLIST_ITEMS, ...made];
      const items = wanted.flatMap((id) => known.filter((item) => item.item_id === id));
      return items.length === wanted.length ? { action: 'test_case', items } : undefined;
    }
    const wanted = texts(body['requirement_ids']);
    const node = body['feature_node_id'];
    const requirements = wanted.flatMap((id) => {
      const head = this.head(project, id);
      return head !== undefined && head.deleted_at === null ? [head] : [];
    });
    return typeof node === 'string' && wanted.length > 0 && requirements.length === wanted.length
      ? { action: 'checklist', node, requirements }
      : undefined;
  }

  private estimate(source: Source): FixtureEntry {
    return answer('estimateAuthoringGeneration', {
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: COST,
      credits_available_micro: 1_240_000_000,
      cap_blocked: false,
      opt_in: 'on',
      output_kind: source.action,
      output_schema_version: `${source.action}.v1`,
    });
  }

  private create(project: string, source: Source): FixtureEntry {
    const id = fixtureId('01', ++this.made);
    const items: ChecklistItemDto[] = [];
    const cases: ManualCaseDetailDto[] = [];
    const origin = new Map<string, string>();
    if (source.action === 'checklist') {
      for (const requirement of source.requirements) {
        for (const outcome of ['accepted input', 'refused input']) {
          const title = `${requirement.title}: ${outcome}`;
          const item = draftItem(++this.made, source.node, title, items.length);
          items.push(item);
          origin.set(item.item_id, requirement.requirement_id);
        }
      }
    } else {
      cases.push(...source.items.map((item) => draftCase(++this.made, item)));
    }
    const made = [
      ...items.map((item) => ({ entity_kind: 'checklist_item' as const, entity_id: item.item_id })),
      ...cases.map((row) => ({ entity_kind: 'manual_test_case' as const, entity_id: row.case_id })),
    ];
    const refs: GenerationOutputRef[] = made.map((draft) => ({
      ...draft,
      version_id: fixtureId('04', ++this.made),
      version_no: 1,
      state: 'draft',
      priority_flagged: false,
    }));
    const detail = {
      ...(detailSpecimen.body as GenerationDetailDto),
      generation_id: id,
      action: source.action,
      output_schema_version: `${source.action}.v1`,
      prompt_version: `${source.action}.2026-12`,
      output_refs: refs,
      accepted_refs: [],
      ...(source.action === 'checklist'
        ? {
            requirements: source.requirements.map((requirement, index) => ({
              label: `R${index + 1}`,
              requirement_id: requirement.requirement_id,
              version_id: requirement.head_version_id,
              version_no: requirement.head_version_no,
            })),
          }
        : {}),
    };
    this.runs.set(id, { project, detail, items, cases, origin });
    const receipt = {
      generation_id: id,
      state: 'queued',
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: COST,
    };
    return answer('createAuthoringGeneration', receipt, { status: 202 });
  }

  private accept(request: HttpRequest<unknown>, run: Run): FixtureEntry | undefined {
    const body = objectBody(request);
    const named = Array.isArray(body['refs']) ? body['refs'] : [];
    const ids = new Set(
      named.flatMap((row: unknown) =>
        typeof row === 'object' && row !== null && 'entity_id' in row ? [row.entity_id] : [],
      ),
    );
    const chosen = run.detail.output_refs.filter((ref) => ids.has(ref.entity_id));
    if (
      request.headers.get('If-Match') !== `"${run.detail.version}"` ||
      chosen.length !== ids.size
    ) {
      return findFixtureEntry('acceptAuthoringGeneration', 'accept-conflict');
    }
    if (chosen.some((ref) => ref.state !== 'draft')) {
      return findFixtureEntry('acceptAuthoringGeneration', 'not-a-draft');
    }
    const accepted: GenerationAcceptedRef[] = chosen.map((ref) => ({
      entity_kind: ref.entity_kind,
      entity_id: ref.entity_id,
      version_id: fixtureId('05', ++this.made),
      version_no: ref.version_no + 1,
    }));
    this.publish(run, accepted);
    this.offerCases(run, accepted);
    const written = this.linkAccepted(run, accepted);
    return answer('acceptAuthoringGeneration', { accepted, changed: true, links_written: written });
  }

  private publish(run: Run, accepted: readonly GenerationAcceptedRef[]): void {
    const published = new Map(accepted.map((row) => [row.entity_id, row]));
    run.items.forEach((item, index) => {
      if (published.has(item.item_id)) {
        run.items[index] = { ...item, state: 'active', version: item.version + 1 };
      }
    });
    run.cases.forEach((row, index) => {
      if (published.has(row.case_id)) {
        run.cases[index] = { ...row, state: 'approved', version: row.version + 1 };
      }
    });
    run.detail = {
      ...run.detail,
      version: run.detail.version + 1,
      output_refs: run.detail.output_refs.map((ref) => {
        const next = published.get(ref.entity_id);
        if (next === undefined) return ref;
        const state = ref.entity_kind === 'checklist_item' ? 'active' : 'approved';
        return { ...ref, state, version_id: next.version_id, version_no: next.version_no };
      }),
      accepted_refs: [...run.detail.accepted_refs, ...accepted],
    };
  }

  /** An accepted case is what a manual run can take, so the other scenarios learn of it. */
  private offerCases(run: Run, accepted: readonly GenerationAcceptedRef[]): void {
    const ids = new Set(accepted.map((row) => row.entity_id));
    for (const detail of run.cases.filter((row) => ids.has(row.case_id))) {
      const origin = [...this.runs.values()]
        .map((made) => made.origin.get(detail.checklist_item_id))
        .find((id) => id !== undefined);
      const head = origin === undefined ? undefined : this.head(run.project, origin);
      const title = this.featureTitle(detail.node_id);
      this.accepted.add({
        project: run.project,
        detail,
        requirement:
          head === undefined
            ? null
            : {
                id: head.requirement_id,
                title: head.title,
                externalRef: head.external_ref,
                versionNo: head.head_version_no,
              },
        feature: title === undefined ? null : { id: detail.node_id, title },
      });
    }
  }

  private linkAccepted(run: Run, accepted: readonly GenerationAcceptedRef[]): number {
    let written = 0;
    for (const pin of run.detail.requirements ?? []) {
      const items = accepted
        .map((row) => row.entity_id)
        .filter((id) => run.origin.get(id) === pin.requirement_id);
      if (items.length === 0) continue;
      this.link(run.project, pin.requirement_id, pin.version_no, items);
      written += items.length;
    }
    return written;
  }

  private acceptedItems(project: string): ChecklistItemDto[] {
    return [...this.runs.values()]
      .filter((run) => run.project === project)
      .flatMap((run) => run.items.filter((item) => item.state === 'active'));
  }

  private listItems(request: HttpRequest<unknown>, project: string): FixtureEntry | undefined {
    const query = (key: string) => queryParameter(request.urlWithParams, key);
    const generation = query('generation_id');
    const state = query('state');
    let rows: ChecklistItemDto[];
    if (generation !== null) {
      const run = this.runs.get(generation);
      if (run === undefined || run.project !== project) return undefined;
      rows = run.items.filter((item) => state === null || item.state === state);
    } else {
      const made = this.acceptedItems(project);
      if (state !== 'active' || made.length === 0) return undefined;
      rows = [...CHECKLIST_ITEMS.filter((item) => item.state === 'active'), ...made];
    }
    const limit = Number(query('limit') ?? '') || 50;
    const page = pageOf(rows, (item) => item.item_id, limit, query('cursor'));
    return answer('listChecklistItems', page);
  }

  private readCase(id: string): FixtureEntry | undefined {
    const found = [...this.runs.values()]
      .flatMap((run) => run.cases)
      .find((row) => row.case_id === id);
    return found === undefined
      ? undefined
      : answer('getManualCase', found, { etag: `"${found.version}"` });
  }
}
