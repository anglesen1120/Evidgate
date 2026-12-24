import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import {
  ActivatedRoute,
  Router,
  convertToParamMap,
  type NavigationExtras,
  type ParamMap,
} from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { entry, FakeAuditDataService, refused } from './audit-page.test-support';
import { AuditDataService } from '../../../core/data/audit-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { NO_PROJECTS } from '../../../core/session/session.types';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { AuditPage } from './audit.page';

provideLayoutTestStubs();

const PROJECTS = [
  { id: 'p1', org_id: 'org1', name: 'Checkout' },
  { id: 'p2', org_id: 'org2', name: 'Payments' },
];

describe('AuditPage project scope, error actions and recent changes', () => {
  let data: FakeAuditDataService;
  const org = signal<{ id: string; name: string } | null>({ id: 'org1', name: 'Acme' });
  const projects = signal<readonly { id: string; org_id: string; name: string }[]>(PROJECTS);
  const query = new BehaviorSubject<ParamMap>(convertToParamMap({}));
  const navigate = vi.fn((_commands: unknown[], extras: NavigationExtras) => {
    query.next(convertToParamMap(extras.queryParams ?? {}));
    return Promise.resolve(true);
  });

  beforeEach(() => {
    query.next(convertToParamMap({}));
    navigate.mockClear();
    data = new FakeAuditDataService();
    org.set({ id: 'org1', name: 'Acme' });
    projects.set(PROJECTS);
    TestBed.configureTestingModule({
      imports: [AuditPage],
      providers: [
        provideZonelessChangeDetection(),
        { provide: AuditDataService, useValue: data },
        { provide: SessionStore, useValue: { currentOrg: org, projects, has: () => true } },
        { provide: Router, useValue: { navigate } },
        {
          provide: ActivatedRoute,
          useValue: { queryParamMap: query, snapshot: { data: {} } },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function render() {
    const fixture = TestBed.createComponent(AuditPage);
    await fixture.whenStable();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  it('reads and names the project the URL asks for', async () => {
    query.next(convertToParamMap({ project_id: 'p1' }));
    const { root } = await render();
    expect(data.list).toHaveBeenLastCalledWith('org1', { limit: 20, project_id: 'p1' });
    expect(root.querySelector('app-audit-export dl')?.textContent).toContain('Checkout');
  });

  it("drops another organization's project id instead of sending it", async () => {
    query.next(convertToParamMap({ project_id: 'p2' }));
    const { root } = await render();
    expect(data.list.mock.calls.some(([, sent]) => 'project_id' in sent)).toBe(false);
    expect(navigate.mock.lastCall?.[1].queryParams).toMatchObject({ project_id: null });
    expect(root.querySelector('app-audit-export dl')?.textContent).not.toContain('Payments');
  });

  it('loads nothing for a project link until the project list is read', async () => {
    projects.set(NO_PROJECTS);
    query.next(convertToParamMap({ project_id: 'p1' }));
    const { fixture } = await render();
    expect(data.list).not.toHaveBeenCalled();
    projects.set(PROJECTS);
    await fixture.whenStable();
    expect(data.list.mock.calls).toEqual([['org1', { limit: 20, project_id: 'p1' }]]);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('drops the project id of an organization that has no project from the URL', async () => {
    projects.set([]);
    query.next(convertToParamMap({ project_id: 'p1' }));
    await render();
    expect(data.list.mock.calls.some(([, sent]) => 'project_id' in sent)).toBe(false);
    expect(navigate.mock.lastCall?.[1].queryParams).toMatchObject({ project_id: null });
  });

  it('does not carry the project filter to the next organization', async () => {
    query.next(convertToParamMap({ project_id: 'p1' }));
    const { fixture } = await render();
    data.list.mockClear();
    org.set({ id: 'org2', name: 'Other' });
    await fixture.whenStable();
    expect(data.list).toHaveBeenCalled();
    for (const [orgId, sent] of data.list.mock.calls) {
      expect(orgId).toBe('org2');
      expect(sent).not.toHaveProperty('project_id');
    }
  });

  it('offers no export or header link while the load has failed', async () => {
    data.list.mockRejectedValueOnce(new ApiRequestError(refused));
    const { root } = await render();
    expect(root.querySelector('[data-audit-export]')).toBeNull();
    expect(root.querySelector('[data-audit-security-link]')).toBeNull();
    expect(root.querySelector('app-audit-recent-changes')).toBeNull();
  });

  it('does not link to Security events while that tab is not available', async () => {
    const { root } = await render();
    expect(root.querySelector('[data-audit-export]')).not.toBeNull();
    expect(root.querySelector('[data-audit-security-link]')).toBeNull();
  });

  it('repeats at most the five newest loaded rows as recent changes', async () => {
    data.list.mockResolvedValueOnce({
      items: Array.from({ length: 7 }, (_, index) =>
        entry(`row-${index}`, { action: `custom.action-${index}` }),
      ),
      next_cursor: null,
    });
    const { root } = await render();
    const recent = [...root.querySelectorAll('app-audit-recent-changes li')];
    expect(recent).toHaveLength(5);
    expect(recent[0]?.textContent).toContain('custom.action-0');
    expect(recent[4]?.textContent).toContain('custom.action-4');
  });
});
