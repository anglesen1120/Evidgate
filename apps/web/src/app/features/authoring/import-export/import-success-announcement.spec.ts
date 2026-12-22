import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import type { ImportResponse } from '@evidgate/sdk';
import { of } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ExportStore } from './export.store';
import { ImportExportDataService } from './import-export-data.service';
import { ImportExportPage } from './import-export.page';
import { ImportStore } from './import.store';

const text =
  'kind,node_key,parent_key,requirement_key,node_kind,title,requirement_kind,external_ref,body,acceptance_criteria,severity,tags,order\nnode,n1,,,module,Safe title,,,,,,,0\n';
const preview: ImportResponse = {
  batch_id: null,
  counts: { created: 1, updated: 0, restored: 0, unchanged: 0 },
  rows: [{ index: 1, key: 'n1', kind: 'node', outcome: 'create', code: null }],
};
const committed: ImportResponse = {
  ...preview,
  batch_id: '018f0000-0000-7000-8000-00000000af13',
};

provideLayoutTestStubs();

describe('import success announcement', () => {
  const upload = vi.fn<ImportExportDataService['importFile']>();

  beforeEach(() => {
    upload.mockReset().mockResolvedValue(preview);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: 'project', name: 'Storefront', case_prefix: 'SHOP' }),
            has: () => true,
            onSessionEnd: () => () => undefined,
          },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate: signal(true),
            narrow: computed(() => false),
            allowsMutation: () => true,
          },
        },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { data: { pageHeadingLevel: 1 } },
            queryParamMap: of(convertToParamMap({})),
          },
        },
      ],
    });
    TestBed.overrideComponent(ImportExportPage, {
      set: {
        providers: [
          ImportStore,
          ExportStore,
          {
            provide: ImportExportDataService,
            useValue: {
              importFile: upload,
              exportFile: vi.fn(),
              listVersions: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
            },
          },
        ],
      },
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function previewed() {
    const fixture = TestBed.createComponent(ImportExportPage);
    fixture.detectChanges();
    const store = fixture.debugElement.injector.get(ImportStore);
    const source = new File([text], 'preview.csv', { type: 'text/csv' });
    Object.defineProperty(source, 'text', { value: () => Promise.resolve(text) });
    store.selectFile(source);
    await fixture.whenStable();
    await store.preview();
    await fixture.whenStable();
    const host = fixture.nativeElement as HTMLElement;
    const find = (selector: string): HTMLElement => {
      const found = host.querySelector<HTMLElement>(selector);
      if (!found) throw new Error(`Missing ${selector}`);
      return found;
    };
    /** Live regions that would speak the success text on their own. */
    const speaking = () =>
      [...host.querySelectorAll('[aria-live], [role="status"], [role="alert"]')].filter(
        (region) =>
          region.getAttribute('aria-live') !== 'off' &&
          region.textContent.includes('Import confirmed'),
      );
    return { fixture, find, speaking };
  }

  it('is read once, as the name of the section that takes focus', async () => {
    const { fixture, find, speaking } = await previewed();
    upload.mockResolvedValueOnce(committed);
    const confirm = find('[data-import-confirm]');
    confirm.focus();
    confirm.click();
    await vi.waitFor(() => expect(document.activeElement).toBe(find('[data-import-success]')));
    await fixture.whenStable();
    expect(find('[data-import-success]').getAttribute('aria-label')).toContain('Import confirmed');
    expect(speaking()).toHaveLength(0);
  });

  it('is announced by one live region when the visitor moved focus elsewhere', async () => {
    const { fixture, find, speaking } = await previewed();
    // This project compiles to ES2022, which has no `Promise.withResolvers`.
    let resolve: (value: ImportResponse) => void = () => {
      throw new Error('Confirm is not pending');
    };
    upload.mockImplementationOnce(
      () =>
        new Promise<ImportResponse>((complete) => {
          resolve = complete;
        }),
    );
    const confirm = find('[data-import-confirm]');
    confirm.focus();
    confirm.click();
    await fixture.whenStable();
    const elsewhere = find('[data-impex-export-tab]');
    elsewhere.focus();
    resolve(committed);
    await vi.waitFor(() => expect(speaking()).toHaveLength(1));
    expect(document.activeElement).toBe(elsewhere);
  });
});
