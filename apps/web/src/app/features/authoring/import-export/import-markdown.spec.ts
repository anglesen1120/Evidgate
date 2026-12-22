import { signal } from '@angular/core';
import { TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ImportResponse } from '@evidgate/sdk';
import { SessionStore } from '../../../core/session/session.store';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ExportStore } from './export.store';
import { ImportExportDataService } from './import-export-data.service';
import { ImportOptionHarness, ImportPageHarness } from './import-export-page.harness';
import { IMPEX_COPY } from './import-export.copy';
import { ImportExportPage } from './import-export.page';
import { ImportStore } from './import.store';

provideLayoutTestStubs();
const base = '/orgs/org/projects/project/authoring';
const report: ImportResponse = {
  batch_id: null,
  counts: { created: 1, updated: 0, restored: 0, unchanged: 0 },
  rows: [{ index: 1, key: 's1', kind: 'requirement', outcome: 'create', code: null }],
};
function refusal(details: ApiError['details']) {
  return new ApiRequestError({
    kind: 'validation',
    status: 422,
    code: 'request_invalid',
    message: 'PRIVATE REFUSED LINE',
    requestId: null,
    retryable: false,
    retryAfterSeconds: null,
    details,
  });
}

describe('Markdown requirement import on the import page', () => {
  const upload = vi.fn<ImportExportDataService['importFile']>();
  beforeEach(() => {
    upload.mockReset().mockResolvedValue(report);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path: 'orgs/:orgId/projects/:projectId/authoring/import-export',
            component: ImportExportPage,
          },
        ]),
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
          useValue: { canMutate: signal(true), narrow: signal(false), allowsMutation: () => true },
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
              listVersions: () => Promise.resolve({ items: [], next_cursor: null }),
            },
          },
        ],
      },
    });
  });

  async function setup(source?: File, query = '') {
    const router = await RouterTestingHarness.create(`${base}/import-export${query}`);
    const { fixture } = router;
    const debug = router.routeDebugElement;
    if (!debug) throw new Error('The import route did not render');
    const store = debug.injector.get(ImportStore);
    if (source) store.selectFile(source);
    await fixture.whenStable();
    const harness = await TestbedHarnessEnvironment.loader(fixture).getHarness(ImportPageHarness);
    const settle = async () => {
      fixture.detectChanges();
      await fixture.whenStable();
    };
    const options = async () => {
      await settle();
      const found =
        await TestbedHarnessEnvironment.documentRootLoader(fixture).getAllHarnesses(
          ImportOptionHarness,
        );
      return Promise.all(found.map((option) => option.text()));
    };
    return { store, harness, settle, options };
  }

  it('locks an .md file to Markdown without a browser read and offers the requirement help', async () => {
    const source = new File(['# Story'], 'outline.md');
    const text = vi.spyOn(source, 'text');
    const { store, harness } = await setup(source);
    expect(await harness.attr('[data-import-file]', 'accept')).toContain('.md,');
    expect(await harness.attr('[data-import-file]', 'accept')).toContain('text/markdown');
    expect(store.work().format).toBe('markdown');
    expect(await harness.textAt('#authoring-import-format')).toBe('Markdown');
    expect(await harness.attr('#authoring-import-format', 'disabled')).not.toBeNull();
    expect(await harness.textAt('app-inline-feedback#import-format-lock-reason')).toBe(
      IMPEX_COPY.markdownFormatLocked,
    );
    expect(await harness.text()).toContain(IMPEX_COPY.markdownPreview);
    const help = await harness.textAt('#import-requirement-help');
    expect(help).toBe(IMPEX_COPY.requirementHelp);
    expect(help).toContain('kind=requirement');
    expect(help).toContain('parent_key');
    expect(help).toContain('A title is not a unique key.');
    store.setFormat('csv');
    expect(store.work().format).toBe('markdown');
    expect(text).not.toHaveBeenCalled();
  });

  it('labels Markdown refusals by source line and leaves a whole-file refusal unnumbered', async () => {
    const { harness, settle } = await setup(new File(['- orphan'], 'outline.md'));
    upload.mockRejectedValueOnce(refusal([{ index: 7, path: '/row', reason: 'orphan_row' }]));
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.textAt('#authoring-import-errors')).toContain('Source line 7');
    expect(await harness.textAt('app-import-preview thead')).toContain(IMPEX_COPY.sourceLine);
    upload.mockRejectedValueOnce(refusal([{ index: 0, path: '/rows', reason: 'value_invalid' }]));
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.textAt('#authoring-import-errors')).not.toContain('Source line 0');
    expect(await harness.has('#import-row-0-status')).toBe(false);
  });

  it('labels refused rows of other formats as data rows', async () => {
    const { harness, settle } = await setup(new File(['{}'], 'rows.json'));
    upload.mockRejectedValueOnce(refusal([{ index: 2, path: '/title', reason: 'value_invalid' }]));
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.textAt('#authoring-import-errors')).toContain('Data row 2');
    expect(await harness.textAt('app-import-preview thead')).toContain(IMPEX_COPY.row);
  });

  it('shows no local table before the server has read a Markdown file', async () => {
    const { harness, settle } = await setup(new File(['# Story'], 'outline.md'));
    expect(await harness.has('app-import-preview')).toBe(false);
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.has('app-import-preview')).toBe(true);
  });

  it('refuses a Markdown format on another file with exactly one message', async () => {
    const { store, harness, settle } = await setup(new File(['{}'], 'rows.json'));
    store.setFormat('markdown');
    upload.mockRejectedValueOnce(
      new ApiRequestError({
        ...refusal([{ path: '/format', reason: 'unsupported_format' }]).error,
        code: 'markdown_mismatch',
      }),
    );
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.textAt('#import-file-refusal')).toBe(IMPEX_COPY.markdownMismatch);
    expect(await harness.text()).not.toContain('markdown_mismatch');
    expect(await harness.has('#authoring-import-errors a')).toBe(false);
    expect(await harness.has('[data-import-problems]')).toBe(false);
    expect(await harness.has('[data-import-preview-region]')).toBe(false);
    expect(await harness.has('[data-import-confirm-region]')).toBe(false);
  });

  it.each([
    ['outline.md', report, IMPEX_COPY.requirementConfirmHint],
    ['rows.json', report, IMPEX_COPY.requirementConfirmHint],
    [
      'rows.json',
      { ...report, rows: [{ ...report.rows[0]!, kind: 'case' }] },
      IMPEX_COPY.confirmHint,
    ],
  ])('states what confirming %s will change', async (name, response, hint) => {
    const { harness, settle } = await setup(new File(['{}'], name));
    upload.mockResolvedValueOnce(response as ImportResponse);
    await harness.click('[data-import-preview]');
    await settle();
    expect(await harness.textAt('[data-import-confirm-region]')).toContain(hint);
  });

  it('moves focus to the preview and then to the result instead of dropping it', async () => {
    const { harness, settle } = await setup(new File(['# Story'], 'outline.md'));
    await harness.click('[data-import-preview]');
    await settle();
    expect(document.activeElement?.hasAttribute('data-import-preview-region')).toBe(true);
    // A programmatic focus target keeps its own clearance below the sticky top bar.
    expect(document.activeElement?.className).toContain('scroll-mt-[calc(var(--eg-topbar-height)');
    upload.mockResolvedValueOnce({ ...report, batch_id: 'batch-1' });
    await harness.click('[data-import-confirm]');
    await settle();
    expect(document.activeElement?.hasAttribute('data-import-success')).toBe(true);
    expect(document.activeElement?.className).toContain('scroll-mt-[calc(var(--eg-topbar-height)');
  });

  it('moves focus to a refusal that lists no problems', async () => {
    const { harness, settle } = await setup(new File(['# Story'], 'outline.md'));
    upload.mockRejectedValueOnce(refusal([]));
    await harness.click('[data-import-preview]');
    await settle();
    expect(document.activeElement?.id).toBe('import-file-refusal');
    expect(document.activeElement?.className).toContain('scroll-mt-[calc(var(--eg-topbar-height)');
  });

  it('adds Markdown to the import formats only; export keeps its three', async () => {
    const { harness, settle, options } = await setup(new File(['{}'], 'rows.json'));
    await harness.click('#authoring-import-format');
    expect(await options()).toEqual(['CSV', 'JSON', 'XLSX', 'Markdown']);
    await harness.key('#authoring-import-format', TestKey.ESCAPE);
    await harness.click('[data-impex-export-tab]');
    await settle();
    await harness.click('#authoring-export-format');
    expect(await options()).toEqual(['CSV', 'JSON', 'XLSX']);
  });

  it('links back to the requirements route of the same project', async () => {
    const { harness } = await setup(undefined, '?returnTo=requirements');
    expect(await harness.attr('a[data-view-requirements]', 'href')).toBe(`${base}/requirements`);
  });

  it.each(['', '?returnTo=https%3A%2F%2Fevil.example', '?returnTo=%2Fadmin'])(
    'shows no return link for "%s"',
    async (query) => {
      const { harness } = await setup(undefined, query);
      expect(await harness.has('a[data-view-requirements]')).toBe(false);
    },
  );
});
