import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { signal } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import {
  ActivatedRoute,
  convertToParamMap,
  type NavigationExtras,
  provideRouter,
  Router,
} from '@angular/router';
import type { MembershipView } from '@evidgate/sdk';
import { BehaviorSubject } from 'rxjs';

import { SessionStore } from '../../core/session/session.store';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringCaseTableComponent } from './authoring-case-table.component';
import { AuthoringDataService } from './authoring-data.service';

const ADA = '018f0000-0000-7000-8000-00000000a001';
const PENDING = '018f0000-0000-7000-8000-00000000a002';

class FilterHarness extends ComponentHarness {
  static hostSelector = 'app-authoring-case-table';
  readonly source = this.locatorFor('#authoring-case-source');
  readonly owner = this.locatorFor('#authoring-case-owner');
  readonly apply = this.locatorFor('[data-case-apply]');
  readonly invalidLink = this.locatorForOptional('[data-case-invalid-link]');
  readonly invalidClear = this.locatorFor('[data-case-invalid-link] button');
}

const member = (id: string, email: string, userId: string | null): MembershipView =>
  ({ id, invited_email: email, user_id: userId }) as MembershipView;

function options(): HTMLElement[] {
  return [...document.querySelectorAll<HTMLElement>('[role="option"]')];
}

describe('AuthoringCaseTableComponent source and creator filters', () => {
  provideLayoutTestStubs();
  const query = new BehaviorSubject(convertToParamMap({}));
  const list = vi.fn<AuthoringDataService['listManualCases']>();
  const listMembers = vi.fn<AuthoringDataService['listMembers']>();
  const navigate =
    vi.fn<(commands: readonly unknown[], extras?: NavigationExtras) => Promise<boolean>>();
  const readsMembers = signal(true);
  let fixture: ComponentFixture<AuthoringCaseTableComponent>;

  beforeEach(() => {
    readsMembers.set(true);
    query.next(convertToParamMap({}));
    navigate.mockReset().mockResolvedValue(true);
    list.mockReset().mockResolvedValue({ items: [], next_cursor: null });
    listMembers
      .mockReset()
      .mockResolvedValue([
        member(ADA, 'ada@example.test', 'user-1'),
        member(PENDING, 'invited@example.test', null),
      ]);
    TestBed.configureTestingModule({
      imports: [AuthoringCaseTableComponent],
      providers: [
        provideRouter([]),
        { provide: Router, useValue: { navigate } },
        {
          provide: SessionStore,
          useValue: { has: (code: string) => code === 'membership:read' && readsMembers() },
        },
        { provide: AuthoringDataService, useValue: { listManualCases: list, listMembers } },
        {
          provide: NarrowMutationPolicy,
          useValue: { canMutate: signal(true), narrow: signal(false), allowsMutation: () => true },
        },
        {
          provide: ActivatedRoute,
          useValue: {
            queryParamMap: query,
            pathFromRoot: [
              {
                paramMap: new BehaviorSubject(
                  convertToParamMap({ orgId: 'org', projectId: 'project' }),
                ),
              },
            ],
          },
        },
      ],
    });
  });

  async function mount() {
    fixture = TestBed.createComponent(AuthoringCaseTableComponent);
    fixture.detectChanges();
    await fixture.whenStable();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, FilterHarness);
  }

  it('sends both filters from the URL to the server and names the chosen creator', async () => {
    query.next(convertToParamMap({ source: 'ai', owner: ADA }));
    const harness = await mount();
    expect(list.mock.lastCall?.[1]).toMatchObject({ source: 'ai', owner: ADA });
    expect(await (await harness.source()).text()).toContain('AI');
    expect(await (await harness.owner()).text()).toContain('ada@example.test');
  });

  it('names a creator this reader cannot list without showing the raw member ID', async () => {
    readsMembers.set(false);
    query.next(convertToParamMap({ owner: ADA }));
    const harness = await mount();
    expect(await (await harness.owner()).text()).toBe('Unknown member');
    expect(list.mock.lastCall?.[1]).toMatchObject({ owner: ADA });
  });

  it('offers All, Me and the members who have an account', async () => {
    const harness = await mount();
    await (await harness.owner()).click();
    await fixture.whenStable();
    expect(options().map((option) => option.textContent?.trim())).toEqual([
      'All',
      'Me',
      'ada@example.test',
    ]);
    expect(listMembers).toHaveBeenCalledWith('org', expect.any(AbortSignal));
  });

  it('offers only All and Me, and reads no member, without the membership permission', async () => {
    readsMembers.set(false);
    const harness = await mount();
    await (await harness.owner()).click();
    await fixture.whenStable();
    expect(options().map((option) => option.textContent?.trim())).toEqual(['All', 'Me']);
    expect(listMembers).not.toHaveBeenCalled();
  });

  it('writes both choices to the URL and drops the cursor of the old filters', async () => {
    query.next(convertToParamMap({ cursor: 'second' }));
    const harness = await mount();
    for (const [trigger, choice] of [
      [await harness.source(), 'Manual'],
      [await harness.owner(), 'Me'],
    ] as const) {
      await trigger.click();
      await fixture.whenStable();
      options()
        .find((option) => option.textContent?.trim() === choice)
        ?.click();
      await fixture.whenStable();
    }
    await (await harness.apply()).click();
    expect(navigate.mock.lastCall?.[1]?.queryParams).toMatchObject({
      source: 'manual',
      owner: 'me',
      cursor: null,
    });
  });

  it('refuses a malformed creator link instead of listing every case', async () => {
    query.next(convertToParamMap({ owner: 'somebody' }));
    const harness = await mount();
    const notice = await harness.invalidLink();
    expect(await notice?.text()).toContain('Invalid creator link');
    expect(await notice?.text()).not.toContain('checklist');
    expect(list).not.toHaveBeenCalled();
    await (await harness.invalidClear()).click();
    expect(navigate).toHaveBeenCalledWith(
      [],
      expect.objectContaining({ queryParams: { owner: null, cursor: null } }),
    );
  });
});
