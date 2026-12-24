import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { ChangeDetectionStrategy, Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { SupportGrantList } from '@evidgate/sdk';
import { SupportGrantsDataService } from '../../core/data/support-grants-data.service';
import { ActiveSupportStore } from '../../features/settings/support-access/active-support.store';
import { SupportAccessPage } from '../../features/settings/support-access/support-access.page';
import {
  apiFailure,
  fakeSupportData,
  fakeSupportSession,
  grantPage,
  supportGrant,
  supportProviders,
  type FakeSupportSession,
} from '../../features/settings/support-access/support-access.test-support';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { ENTRY_ACTIVE } from '../nav/entry-active';
import { SupportAccessBannerComponent } from './support-access-banner.component';

provideLayoutTestStubs();

const TITLE = 'Evidgate support has access to this organization';

class BannerHarness extends ComponentHarness {
  static hostSelector = 'app-support-access-banner';
  readonly text = async () => (await this.host()).text();
  readonly role = async () => (await this.host()).getAttribute('role');
  readonly link = this.locatorForOptional('a');
  readonly buttons = this.locatorForAll('button');
}

@Component({
  imports: [SupportAccessBannerComponent, SupportAccessPage],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: '<app-support-access-banner /><app-support-access-page />',
})
class BannerWithTab {}

const approved = () => supportGrant({ state: 'approved' });

describe('SupportAccessBannerComponent', () => {
  const data = fakeSupportData();
  let session: FakeSupportSession;

  beforeEach(() => {
    data.list.mockReset().mockResolvedValue(grantPage([approved()]));
    data.approve.mockReset().mockResolvedValue(undefined);
    data.revoke.mockReset().mockResolvedValue(undefined);
    session = fakeSupportSession();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: SupportGrantsDataService, useValue: data },
        ...supportProviders(session),
      ],
    });
  });
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  async function render(): Promise<BannerHarness> {
    const fixture = TestBed.createComponent(SupportAccessBannerComponent);
    return TestbedHarnessEnvironment.harnessForFixture(fixture, BannerHarness);
  }

  it('shows open access as plain text while the build does not serve the tab', async () => {
    const banner = await render();
    expect(await banner.role()).toBe('status');
    expect(await banner.text()).toContain(TITLE);
    expect(await banner.text()).toContain('Access ends');
    expect(await banner.link()).toBeNull();
    expect(await banner.text()).not.toContain('Review support access');
  });

  it('announces open access with its end time, a link to the tab and no dismissal', async () => {
    TestBed.overrideProvider(ENTRY_ACTIVE, { useValue: () => true });
    const banner = await render();
    expect(await banner.role()).toBe('status');
    expect(await banner.text()).toContain(TITLE);
    expect(await banner.text()).toContain('Access ends');
    expect(await (await banner.link())?.getAttribute('href')).toBe(
      '/orgs/org-1/settings/support-access',
    );
    expect(await banner.buttons()).toHaveLength(0);
  });

  it.each(['requested', 'revoked', 'expired'] as const)(
    'stays empty for a %s grant',
    async (state) => {
      data.list.mockResolvedValue(grantPage([supportGrant({ state })]));
      const banner = await render();
      expect(await banner.text()).toBe('');
    },
  );

  it('neither reads nor shows anything without support:read', async () => {
    session.granted.set(new Set(['support:approve']));
    const banner = await render();
    expect(await banner.text()).toBe('');
    expect(data.list).not.toHaveBeenCalled();
  });

  // This is the spec that turns red when the organization check in the banner source is removed.
  it('never raises the banner for a grant of another organization', async () => {
    data.list.mockResolvedValue(
      grantPage([supportGrant({ state: 'approved', org_id: 'org-other' })]),
    );
    const banner = await render();
    expect(data.list).toHaveBeenCalledWith('org-1', expect.anything(), expect.anything());
    expect(await banner.text()).toBe('');
  });

  it('drops the banner on an organization switch and ignores the late answer', async () => {
    let answerFirst: (page: SupportGrantList) => void = () => undefined;
    data.list.mockImplementation((orgId) =>
      orgId === 'org-1'
        ? new Promise((resolve) => {
            answerFirst = resolve;
          })
        : Promise.resolve(grantPage([])),
    );
    const fixture = TestBed.createComponent(SupportAccessBannerComponent);
    fixture.detectChanges();
    session.currentOrg.set({ id: 'org-2', name: 'Other' });
    fixture.detectChanges();
    answerFirst(grantPage([approved()]));
    await fixture.whenStable();
    expect((fixture.nativeElement as HTMLElement).textContent?.trim()).toBe('');
    expect(data.list).toHaveBeenLastCalledWith('org-2', expect.anything(), expect.anything());
  });

  it('removes an open banner when the next organization has no access', async () => {
    data.list.mockImplementation((orgId) =>
      Promise.resolve(grantPage(orgId === 'org-1' ? [approved()] : [])),
    );
    const banner = await render();
    expect(await banner.text()).toContain(TITLE);
    session.currentOrg.set({ id: 'org-2', name: 'Other' });
    expect(await banner.text()).toBe('');
  });

  it('finds an open grant on a later page', async () => {
    data.list.mockImplementation((_org, { cursor }) =>
      Promise.resolve(
        cursor === 'next-1'
          ? grantPage([approved()])
          : grantPage([supportGrant({ state: 'requested' })], 'next-1'),
      ),
    );
    const banner = await render();
    expect(await banner.text()).toContain(TITLE);
  });

  it('stops paging at grants too old to be open', async () => {
    const old = new Date(Date.now() - 200 * 60 * 60 * 1000).toISOString();
    data.list.mockResolvedValue(
      grantPage([supportGrant({ state: 'expired', created_at: old })], 'next-1'),
    );
    await render();
    expect(data.list).toHaveBeenCalledTimes(1);
  });

  it('disappears at the instant the grant expires', async () => {
    vi.useFakeTimers();
    data.list.mockResolvedValue(
      grantPage([
        supportGrant({
          state: 'approved',
          expires_at: new Date(Date.now() + 60_000).toISOString(),
        }),
      ]),
    );
    const store = TestBed.inject(ActiveSupportStore);
    store.load();
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(0);
    TestBed.tick();
    expect(store.active()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(59_999);
    TestBed.tick();
    expect(store.active()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(1);
    TestBed.tick();
    expect(store.active()).toHaveLength(0);
  });

  it('keeps showing known access when a refresh fails', async () => {
    const banner = await render();
    expect(await banner.text()).toContain(TITLE);
    data.list.mockRejectedValue(apiFailure({ kind: 'unavailable', status: 503 }));
    TestBed.inject(ActiveSupportStore).reload();
    expect(await banner.text()).toContain(TITLE);
  });

  it('appears after an approval and goes after a revocation, without a page reload', async () => {
    data.list.mockResolvedValue(grantPage([supportGrant()]));
    const fixture = TestBed.createComponent(BannerWithTab);
    const loader = TestbedHarnessEnvironment.loader(fixture);
    const banner = await loader.getHarness(BannerHarness);
    const click = async (selector: string) => {
      await fixture.whenStable();
      document.querySelector<HTMLButtonElement>(selector)?.click();
      await fixture.whenStable();
    };
    expect(await banner.text()).toBe('');

    data.list.mockResolvedValue(grantPage([approved()]));
    await click('[data-support-approve]');
    await click('[data-support-submit]');
    expect(data.approve).toHaveBeenCalledTimes(1);
    expect(await banner.text()).toContain(TITLE);

    data.list.mockResolvedValue(grantPage([supportGrant({ state: 'revoked' })]));
    await click('[data-support-revoke]');
    await click('[data-support-submit]');
    expect(data.revoke).toHaveBeenCalledTimes(1);
    expect(await banner.text()).toBe('');
  });
});
