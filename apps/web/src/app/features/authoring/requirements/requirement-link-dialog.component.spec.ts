import { Component, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementLinkDialogComponent } from './requirement-link-dialog.component';
import { REQUIREMENT_LINK_DIALOG_COPY as copy } from './requirement-link-dialog.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { failure, fakeRoute, headOf } from './requirements.testing';

provideLayoutTestStubs();

@Component({
  imports: [HlmDialogImports, RequirementLinkDialogComponent],
  template: `
    <button type="button" data-invoker [hlmDialogTriggerFor]="dialog">{{ label }}</button>
    <hlm-dialog #dialog [autoFocus]="'first-heading'">
      <hlm-dialog-content *hlmDialogPortal="let ctx">
        <app-requirement-link-dialog />
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
class Host {
  protected readonly label = 'Add';
}

function page(ids: readonly string[], next: string | null = null) {
  return { items: ids.map((id) => ({ item_id: id, title: `Item ${id}` })), next_cursor: next };
}

function view(no: number) {
  return { head_version_id: `v${no}`, head_version_no: no } as RequirementCoverageResponse;
}

function setup() {
  const route = fakeRoute();
  const desktop = signal(true);
  const coverageView = signal(view(2));
  const linkFailure = signal<ApiError | null>(null);
  const reviewRequired = signal(false);
  const refusedVersionNo = signal<number | null>(null);
  const coverage = {
    view: coverageView,
    linkBusy: signal(false),
    linkFailure,
    reviewRequired,
    refusedVersionNo,
    linkChanged: signal(true),
    canLink: () => route.canWrite() && desktop(),
    dismissLinkFailure: vi.fn(() => linkFailure.set(null)),
    markReviewed: vi.fn(() => reviewRequired.set(false)),
    link: vi.fn().mockResolvedValue(true),
  };
  const authoring = { listChecklistItems: vi.fn().mockResolvedValue(page(['a'])) };
  const data = {
    getRequirement: vi
      .fn()
      .mockResolvedValue(headOf({ head_version_id: 'v3', head_version_no: 3, body: 'Newer body' })),
  };
  TestBed.configureTestingModule({
    imports: [Host],
    providers: [
      provideZonelessChangeDetection(),
      { provide: RequirementsRoute, useValue: route },
      { provide: RequirementCoverageStore, useValue: coverage },
      { provide: RequirementEditorStore, useValue: { base: signal(headOf()) } },
      { provide: AuthoringDataService, useValue: authoring },
      { provide: RequirementsDataService, useValue: data },
      {
        provide: NarrowMutationPolicy,
        useValue: { canMutate: desktop, narrow: () => !desktop(), allowsMutation: () => desktop() },
      },
    ],
  });
  return { route, desktop, coverage, coverageView, linkFailure, authoring, data };
}

function realSetup() {
  const route = fakeRoute();
  const desktop = signal(true);
  const authoring = {
    listChecklistItems: vi.fn().mockResolvedValue(page(['a'])),
    listManualCases: vi.fn().mockResolvedValue(page(['m'])),
  };
  const data = {
    getRequirement: vi
      .fn()
      .mockResolvedValueOnce(headOf(undefined, '"5"'))
      .mockResolvedValue(
        headOf(
          { head_version_id: 'v3', head_version_no: 3, body: 'Newer body', version: 6 },
          '"6"',
        ),
      ),
    getRequirementCoverage: vi.fn().mockResolvedValue(view(3)),
    createRequirementLink: vi.fn().mockResolvedValue({ link_id: 'l1', changed: true }),
    createRequirement: vi.fn(),
    updateRequirement: vi.fn(),
    deleteRequirement: vi.fn(),
  };
  TestBed.configureTestingModule({
    imports: [Host],
    providers: [
      provideZonelessChangeDetection(),
      RequirementEditorStore,
      RequirementCoverageStore,
      { provide: RequirementsRoute, useValue: route },
      { provide: RequirementsStore, useValue: { rows: signal([]), noteChanged: vi.fn() } },
      { provide: RequirementsDataService, useValue: data },
      { provide: AuthoringDataService, useValue: authoring },
      {
        provide: NarrowMutationPolicy,
        useValue: { canMutate: desktop, narrow: () => !desktop(), allowsMutation: () => desktop() },
      },
    ],
  });
  return { route, data, authoring };
}

async function reopen(): Promise<void> {
  const invoker = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
    '[data-invoker]',
  )!;
  invoker.click();
  await settle();
}

let fixture: ComponentFixture<Host>;

// The overlay renders on its own tick and the fake reads resolve outside change detection.
async function settle(): Promise<void> {
  for (let turn = 0; turn < 2; turn++) {
    fixture.detectChanges();
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }
}

function find(selector: string): HTMLButtonElement | null {
  return document.querySelector<HTMLButtonElement>(`hlm-dialog-content ${selector}`);
}

async function click(selector: string): Promise<void> {
  const element = find(selector);
  if (!element) throw new Error(`Missing ${selector}`);
  element.click();
  await settle();
}

async function open(): Promise<void> {
  fixture = TestBed.createComponent(Host);
  await settle();
  const invoker = (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>(
    '[data-invoker]',
  )!;
  invoker.focus();
  invoker.click();
  await settle();
}

const confirm = () => find('[data-link-confirm]')!;

describe('RequirementLinkDialogComponent', () => {
  afterEach(() => {
    fixture.destroy();
    TestBed.resetTestingModule();
  });

  it('has an accessible name and returns focus to the invoker', async () => {
    setup();
    await open();

    const dialog = document.querySelector('[role="dialog"]')!;
    const title = document.getElementById(dialog.getAttribute('aria-labelledby') ?? '');
    expect(title?.textContent?.trim()).toBe(copy.title);

    await click('footer button');
    await settle();
    expect(document.activeElement?.hasAttribute('data-invoker')).toBe(true);
  });

  it('blocks a moved head until the current version is reviewed and keeps the target', async () => {
    const { coverage, coverageView, linkFailure } = setup();
    coverage.link.mockImplementationOnce(() => {
      linkFailure.set(failure('precondition_failed').error);
      coverageView.set(view(3));
      return Promise.resolve(false);
    });
    await open();
    await click('[data-link-candidate]');
    await click('[data-link-confirm]');

    expect(confirm().disabled).toBe(true);
    expect(find('[data-link-pin]')?.textContent?.trim()).toBe('2');
    expect(find('[data-link-candidate]')?.getAttribute('aria-pressed')).toBe('true');

    await click('[data-link-review]');
    expect(find('[data-link-review-body]')?.textContent).toContain('Newer body');
    expect(confirm().disabled).toBe(false);

    await click('[data-link-confirm]');
    expect(coverage.link.mock.calls).toEqual([
      [{ checklistItemId: 'a' }, 'v2', 2],
      [{ checklistItemId: 'a' }, 'v3', 3],
    ]);
  });

  it('never adopts a head that moved under the open dialog, and stays blocked if review fails', async () => {
    const { coverage, coverageView, data } = setup();
    data.getRequirement.mockRejectedValueOnce(new Error('offline'));
    await open();
    await click('[data-link-candidate]');

    coverageView.set(view(3));
    await settle();
    expect(confirm().disabled).toBe(true);

    await click('[data-link-review]');
    expect(find('[data-link-review-error]')).not.toBeNull();
    expect(confirm().disabled).toBe(true);
    expect(coverage.link).not.toHaveBeenCalled();

    await click('[data-link-review]');
    expect(confirm().disabled).toBe(false);
  });

  it('asks for review when it opens on a head newer than the one the editor loaded', async () => {
    const { coverageView } = setup();
    coverageView.set(view(3));
    await open();
    await click('[data-link-candidate]');

    expect(find('[data-link-pin]')?.textContent?.trim()).toBe('2');
    expect(confirm().disabled).toBe(true);

    await click('[data-link-review]');
    expect(confirm().disabled).toBe(false);
  });

  it('still requires the version review after cancelling and reopening once a link was refused with 412', async () => {
    const { data } = realSetup();
    await open();
    await click('[data-link-candidate]');
    expect(confirm().disabled).toBe(false);

    data.createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    await click('[data-link-confirm]');
    await settle();
    expect(confirm().disabled).toBe(true);
    expect(find('[data-link-pin]')?.textContent?.trim()).toBe('2');

    await click('footer button');
    await reopen();
    await click('[data-link-candidate]');
    expect(find('[data-link-review]')).not.toBeNull();
    expect(confirm().disabled).toBe(true);
    // The reopened dialog pins the new head, but the refused version is still the one reported.
    expect(find('[data-link-conflict] [role="alert"]')?.textContent).toContain(
      `${copy.seenVersion} 2`,
    );

    await click('[data-link-review]');
    expect(confirm().disabled).toBe(false);
    await click('[data-link-confirm]');
    expect(data.createRequirementLink.mock.calls[1]?.[2]).toEqual({
      expected_version_id: 'v3',
      checklist_item_id: 'a',
    });
  });

  it('leaves the seen version line out when the refused number is unknown', async () => {
    const { coverage } = setup();
    coverage.reviewRequired.set(true);
    await open();

    const alert = find('[data-link-conflict] [role="alert"]')?.textContent;
    expect(alert).toContain(copy.headMoved);
    expect(alert).not.toContain(copy.seenVersion);
  });

  it('clears the already linked message when the target type changes', async () => {
    const { coverage } = setup();
    coverage.linkChanged.set(false);
    await open();
    await click('[data-link-candidate]');
    await click('[data-link-confirm]');
    expect(find('[data-already-linked]')).not.toBeNull();

    await click('[data-link-kind="case"]');
    expect(find('[data-already-linked]')).toBeNull();
  });

  it('keeps loaded targets while loading more and after a failed page, then retries', async () => {
    const { authoring } = setup();
    let reject!: (reason: Error) => void;
    authoring.listChecklistItems
      .mockReset()
      .mockResolvedValueOnce(page(['a'], 'c1'))
      .mockReturnValueOnce(new Promise((_, refuse) => (reject = refuse)))
      .mockResolvedValueOnce(page(['b']));
    await open();
    const titles = () =>
      [...document.querySelectorAll('[data-link-candidate] bdi')].map((node) => node.textContent);

    find('[data-link-more]')!.focus();
    await click('[data-link-more]');
    expect(titles()).toEqual(['Item a']);

    reject(new Error('offline'));
    await settle();
    expect(titles()).toEqual(['Item a']);
    expect(find('[data-link-more-error]')).not.toBeNull();

    await click('[data-link-more]');
    expect(titles()).toEqual(['Item a', 'Item b']);
    expect(authoring.listChecklistItems.mock.calls[2]?.[1]).toEqual({
      state: 'active',
      cursor: 'c1',
    });
    expect(document.activeElement?.textContent).toContain('Item b');
  });

  it.each([
    ['permission', copy.blockedPermission],
    ['desktop', 'Desktop required'],
  ])('keeps the choice but blocks linking when %s is lost', async (lost, reason) => {
    const { route, desktop, coverage } = setup();
    await open();
    await click('[data-link-candidate]');
    expect(confirm().disabled).toBe(false);

    if (lost === 'permission') route.canWrite.set(false);
    else desktop.set(false);
    await settle();

    expect(confirm().disabled).toBe(true);
    expect(find('[data-link-blocked]')?.textContent).toContain(reason);
    expect(find('[data-link-candidate]')?.getAttribute('aria-pressed')).toBe('true');
    expect(coverage.link).not.toHaveBeenCalled();
  });
});
