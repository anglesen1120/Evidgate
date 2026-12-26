import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';

import { SessionStore } from '../../core/session/session.store';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../shared/ui/narrow';
import { AuthoringDataService } from './authoring-data.service';
import {
  CHECKOUT,
  fakeTreeData,
  PAYMENTS,
  refusal,
  TreeWriteDialogHarness,
} from './authoring-tree-write.testing';
import { AuthoringPageHarness } from './authoring-tree.testing';
import { AuthoringPage } from './authoring.page';

describe('feature tree writes on the authoring page', () => {
  provideLayoutTestStubs();

  async function render(options: { write: boolean; empty?: boolean }) {
    const data = fakeTreeData(options.empty ? [] : [PAYMENTS, CHECKOUT]);
    TestBed.configureTestingModule({
      imports: [AuthoringPage],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        {
          provide: SessionStore,
          useValue: { has: (code: string) => options.write && code === 'authoring:write' },
        },
        { provide: AuthoringDataService, useValue: data },
        {
          provide: NarrowMutationPolicy,
          useValue: { canMutate: () => true, allowsMutation: () => true, narrow: () => false },
        },
        {
          provide: ActivatedRoute,
          useValue: {
            pathFromRoot: [
              {
                paramMap: new BehaviorSubject(
                  convertToParamMap({ projectId: 'project', orgId: 'org' }),
                ),
              },
            ],
            queryParamMap: new BehaviorSubject(convertToParamMap({})),
            snapshot: { data: { pageHeadingLevel: 1 } },
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(AuthoringPage);
    await fixture.whenStable();
    const page = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuthoringPageHarness);
    return { fixture, page, data };
  }

  function dialog(fixture: ComponentFixture<AuthoringPage>) {
    return TestbedHarnessEnvironment.documentRootLoader(fixture).getHarnessOrNull(
      TreeWriteDialogHarness,
    );
  }

  it('offers no create or edit action without the write permission', async () => {
    const { page } = await render({ write: false });

    expect(await page.addModule()).toBeNull();
    expect(await page.nodeActions()).toEqual([]);
  });

  it('offers nothing to create in an empty project without the write permission', async () => {
    const { page } = await render({ write: false, empty: true });

    expect(await page.emptyAction()).toBeNull();
    expect(await (await page.empty())!.text()).toContain('Someone with permission');
  });

  it('creates the first feature of an empty project from a module and a feature name', async () => {
    const { fixture, page, data } = await render({ write: true, empty: true });
    data.nodes.create
      .mockResolvedValueOnce({ node_id: 'module-made', version: 1 })
      .mockResolvedValueOnce({ node_id: 'feature-made', version: 1 });

    await (await page.emptyAction())!.click();
    const form = (await dialog(fixture))!;
    expect(await form.fieldCount()).toBe(2);
    await form.type(0, 'Accounts');
    await form.type(1, 'Sign in');
    await (await form.submit()).click();
    await fixture.whenStable();

    expect(data.nodes.create.mock.calls.map((made: unknown[]) => made[1])).toEqual([
      { kind: 'module', title: 'Accounts' },
      { kind: 'feature', title: 'Sign in', parent_id: 'module-made' },
    ]);
    expect(await dialog(fixture)).toBeNull();
  });

  it('renames from the row menu and keeps the typed name when the server refuses it', async () => {
    const { fixture, page, data } = await render({ write: true });
    data.nodes.update.mockRejectedValueOnce(refusal('validation', 422, 'parent_deleted'));

    await (await page.actionsFor(PAYMENTS.node_id)).click();
    await (await page.menuItem('data-node-rename')).click();
    const form = (await dialog(fixture))!;
    await form.type(0, 'Billing');
    await (await form.submit()).click();
    await fixture.whenStable();

    expect(data.nodes.update).toHaveBeenCalledWith(
      'project',
      PAYMENTS.node_id,
      { title: 'Billing' },
      PAYMENTS.version,
      expect.any(String),
    );
    expect(await (await form.failure())!.text()).toContain('The parent node no longer exists.');
  });

  it('marks the submit button unavailable while the server wait runs', async () => {
    const { fixture, page, data } = await render({ write: true });
    data.nodes.update.mockRejectedValueOnce(refusal('rate_limited', 429, undefined, 30));

    await (await page.actionsFor(PAYMENTS.node_id)).click();
    await (await page.menuItem('data-node-rename')).click();
    const form = (await dialog(fixture))!;
    await form.type(0, 'Billing');
    const submit = await form.submit();
    expect(await submit.getAttribute('aria-disabled')).toBeNull();
    await submit.click();
    await fixture.whenStable();

    expect(await submit.getAttribute('aria-disabled')).toBe('true');
  });

  it('asks before it deletes, with Cancel focused and nothing sent', async () => {
    const { fixture, page, data } = await render({ write: true });

    await (await page.actionsFor(PAYMENTS.node_id)).click();
    await (await page.menuItem('data-node-delete')).click();
    await fixture.whenStable();
    const form = (await dialog(fixture))!;

    await vi.waitFor(async () => expect(await (await form.cancel()).isFocused()).toBe(true));
    expect(data.nodes.remove).not.toHaveBeenCalled();
    await (await form.cancel()).click();
    expect(data.nodes.remove).not.toHaveBeenCalled();
  });
});
