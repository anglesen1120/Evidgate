import { LiveAnnouncer } from '@angular/cdk/a11y';
import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { NodeDto, RequirementListItemDto } from '@evidgate/sdk';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { apiError } from '../../../shared/testing/http-data.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { AuthoringTreeHarness } from '../authoring-tree.testing';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { fakeRoute, headOf, NARROW_ALLOWED } from './requirements.testing';

provideLayoutTestStubs();

const feature: NodeDto = {
  node_id: '018f0000-0000-7000-8000-000000000301',
  parent_id: '018f0000-0000-7000-8000-000000000300',
  kind: 'feature',
  title: 'Checkout',
  position: 0,
  version: 1,
  child_count: 0,
  item_count: 0,
};

class FieldHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-editor';
  readonly title = this.locatorFor('#requirement-title');
  readonly choose = this.locatorFor('[data-feature-choose]');
  readonly clear = this.locatorForOptional('[data-feature-clear]');
  readonly current = this.locatorFor('[data-feature-current]');
  readonly retry = this.locatorFor('[data-feature-retry]');
  readonly rawId = this.locatorForOptional('input#requirement-feature_node_id');
  readonly save = this.locatorFor('button[type="submit"]');
}

class PickerHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"]';
  readonly createFirst = this.locatorFor('app-empty-pattern button');
}

describe('requirement feature field', () => {
  const route = fakeRoute();
  const data = {
    getRequirement: vi.fn(),
    createRequirement: vi.fn(),
    updateRequirement: vi.fn(),
    deleteRequirement: vi.fn(),
  };
  const authoring = { listTree: vi.fn<AuthoringDataService['listTree']>() };
  const navigate = vi.fn().mockResolvedValue(true);
  let writer = false;

  function tree(items: NodeDto[]): void {
    authoring.listTree.mockImplementation((_project, read) =>
      Promise.resolve(
        read.nodeId
          ? {
              items: [],
              next_cursor: null,
              node: feature,
              path: [{ node_id: feature.parent_id!, kind: 'module', title: 'Payments' }],
            }
          : { items, next_cursor: null },
      ),
    );
  }

  async function mount(requirementId: string | null) {
    route.mode.set(requirementId === null ? 'new' : 'selected');
    route.requirementId.set(requirementId);
    const fixture: ComponentFixture<RequirementEditorComponent> = TestBed.createComponent(
      RequirementEditorComponent,
    );
    fixture.componentRef.setInput('requirementId', requirementId);
    await fixture.whenStable();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, FieldHarness);
    const overlay = TestbedHarnessEnvironment.documentRootLoader(fixture);
    return { fixture, harness, overlay };
  }

  beforeEach(() => {
    vi.resetAllMocks();
    writer = false;
    tree([feature]);
    navigate.mockResolvedValue(true);
    data.createRequirement.mockResolvedValue({ requirement_id: 'r9', version_no: 1 });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: data },
        {
          provide: RequirementsStore,
          useValue: { noteChanged: vi.fn(), rows: signal<RequirementListItemDto[]>([]) },
        },
        { provide: AuthoringDataService, useValue: authoring },
        { provide: SessionStore, useValue: { has: () => writer } },
        { provide: LiveAnnouncer, useValue: { announce: vi.fn() } },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        { provide: Router, useValue: { navigate } },
        RequirementEditorStore,
      ],
    });
  });

  it('sends the node picked by name and never asks for its id', async () => {
    const { fixture, harness, overlay } = await mount(null);
    expect(await harness.rawId()).toBeNull();
    await (await harness.title()).setInputValue('Pay by card');
    await (await harness.title()).dispatchEvent('input');

    await (await harness.choose()).click();
    const picker = await overlay.getHarness(AuthoringTreeHarness);
    const row = await picker.scope(feature.node_id);
    expect(await row.text()).toContain('Checkout');
    await row.click();
    await fixture.whenStable();

    expect(await (await harness.current()).text()).toContain('Payments / Checkout');
    await (await harness.save()).click();
    expect(data.createRequirement.mock.calls[0]?.[1]).toMatchObject({
      feature_node_id: feature.node_id,
    });
  });

  it('shows the stored feature by its place in the tree and can remove it', async () => {
    data.getRequirement.mockResolvedValue(headOf({ feature_node_id: feature.node_id }));

    const { harness } = await mount('r1');

    expect(await (await harness.current()).text()).toContain('Payments / Checkout');
    await (await harness.clear())!.click();
    expect(await (await harness.current()).text()).not.toContain('Checkout');
    expect(await harness.clear()).toBeNull();
  });

  it('does not read the feature again before the server wait is over', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    try {
      data.getRequirement.mockResolvedValue(headOf({ feature_node_id: feature.node_id }));
      authoring.listTree.mockRejectedValueOnce(
        new ApiRequestError({
          ...apiError('rate_limited', 429).error,
          retryable: true,
          retryAfterSeconds: 30,
        }),
      );
      const { harness } = await mount('r1');
      const retry = await harness.retry();

      await retry.click();
      expect(authoring.listTree).toHaveBeenCalledTimes(1);
      expect(await retry.getAttribute('aria-disabled')).toBe('true');
      expect(await retry.text()).toBe('Retry available after the wait');

      await vi.advanceTimersByTimeAsync(30_000);
      expect(await retry.getAttribute('aria-disabled')).toBeNull();
      await retry.click();
      expect(await (await harness.current()).text()).toContain('Payments / Checkout');
      expect(authoring.listTree).toHaveBeenCalledTimes(2);
    } finally {
      vi.useRealTimers();
    }
  });

  it('sends a writer with an empty tree to create the first feature', async () => {
    writer = true;
    tree([]);
    const { fixture, harness, overlay } = await mount(null);

    await (await harness.choose()).click();
    await fixture.whenStable();
    const picker = await overlay.getHarness(PickerHarness);
    await (await picker.createFirst()).click();

    expect(navigate).toHaveBeenCalledWith(['/orgs', 'o1', 'projects', 'p1', 'authoring']);
  });
});
