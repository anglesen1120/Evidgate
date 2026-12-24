import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SupportGrantsDataService } from '../../core/data/support-grants-data.service';
import { SessionStore } from '../../core/session/session.store';
import { QuotaStore } from '../../features/settings/quota-retention/quota.store';
import {
  fakeSupportData,
  grantPage,
  supportGrant,
} from '../../features/settings/support-access/support-access.test-support';
import { NotFoundPage } from '../pages/not-found.page';
import { SCOPE_ORGANIZATIONS, SCOPE_PROJECTS, stubScopeBrowserApis } from './scope.fixture';
import { ShellComponent } from './shell.component';

describe('ShellComponent support access banner', () => {
  const data = fakeSupportData();
  const organization = SCOPE_ORGANIZATIONS[0];
  let restoreBrowserApis: () => void;

  beforeEach(() => {
    restoreBrowserApis = stubScopeBrowserApis();
    data.list
      .mockReset()
      .mockResolvedValue(
        grantPage([supportGrant({ state: 'approved', org_id: organization?.id ?? '' })]),
      );
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    restoreBrowserApis();
  });

  async function render(permission: string): Promise<HTMLElement> {
    TestBed.configureTestingModule({
      imports: [ShellComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([{ path: '**', component: NotFoundPage }]),
        {
          provide: SessionStore,
          useValue: {
            organizations: signal(SCOPE_ORGANIZATIONS),
            projects: signal(SCOPE_PROJECTS),
            currentOrg: signal(organization),
            currentProject: signal(SCOPE_PROJECTS[0]),
            has: (code: string) => code === permission,
          },
        },
        { provide: QuotaStore, useValue: { badge: signal(null), load: vi.fn() } },
        { provide: SupportGrantsDataService, useValue: data },
      ],
    });
    const fixture = TestBed.createComponent(ShellComponent);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('puts the banner in the main landmark for a support reader', async () => {
    const root = await render('support:read');
    const banner = root.querySelector('main#main-content app-support-access-banner');
    expect(banner?.textContent).toContain('Evidgate support has access to this organization');
  });

  it('mounts no banner and reads nothing without support:read', async () => {
    const root = await render('project:read');
    expect(root.querySelector('app-support-access-banner')).toBeNull();
    expect(data.list).not.toHaveBeenCalled();
  });
});
