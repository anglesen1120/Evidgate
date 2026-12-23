// The review store over the real checklist walk: only the HTTP seams are stubbed.
import { TestBed } from '@angular/core/testing';
import type { ChecklistItemDto, ChecklistItemListResponse } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import {
  AuthoringReadsService,
  type ChecklistItemQuery,
} from '../../../core/data/authoring-reads.service';
import { ApiGateway } from '../../../core/http/api-gateway';
import { GenerationReviewStore } from './generation-review.store';
import { PROJECT, RUN, checklistItem, detailWith, outputRef } from './generation-stages.testing';

/** Other drafts of the project that sort ahead of the generation's one. */
const EARLIER_DRAFTS = 2_000;

describe('GenerationReviewStore in a project with many drafts', () => {
  const produced = checklistItem('c1');
  const projectDrafts: readonly ChecklistItemDto[] = [
    ...Array.from({ length: EARLIER_DRAFTS }, (_, index) => checklistItem(`other-${index}`)),
    produced,
  ];
  const queries: ChecklistItemQuery[] = [];
  const call = vi.fn();

  function page(query: ChecklistItemQuery): ChecklistItemListResponse {
    const all = query.generation_id === RUN ? [produced] : projectDrafts;
    const rows = all.filter((row) => row.state === query.state);
    const offset = Number(query.cursor ?? 0);
    const end = offset + (query.limit ?? 50);
    return { items: rows.slice(offset, end), next_cursor: end < rows.length ? String(end) : null };
  }

  beforeEach(() => {
    queries.length = 0;
    call.mockReset().mockResolvedValue({
      changed: true,
      accepted: [
        { entity_kind: 'checklist_item', entity_id: 'c1', version_id: 'v', version_no: 2 },
      ],
    });
    TestBed.configureTestingModule({
      providers: [
        GenerationReviewStore,
        AuthoringGenerationDataService,
        { provide: ApiGateway, useValue: { call } },
        {
          provide: AuthoringReadsService,
          useValue: {
            listChecklistItems: (_project: string, query: ChecklistItemQuery) => {
              queries.push(query);
              return Promise.resolve(page(query));
            },
          },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  it('selects and accepts a generated item at position 2001 of the project drafts', async () => {
    const store = TestBed.inject(GenerationReviewStore);
    store.configure({ canWrite: true, narrow: false });

    store.setRun(PROJECT, RUN, detailWith([outputRef('checklist_item', 'c1')]), '"1"');
    await vi.waitFor(() => expect(store.loading()).toBe(false));

    expect(queries).toEqual([{ state: 'draft', limit: 200, generation_id: RUN }]);
    expect(store.drafts()).toMatchObject([{ readiness: 'ready', title: 'Title c1' }]);
    store.toggle('checklist_item:c1');
    expect(await store.accept()).toHaveLength(1);
    expect(call).toHaveBeenCalledTimes(1);
  });
});
