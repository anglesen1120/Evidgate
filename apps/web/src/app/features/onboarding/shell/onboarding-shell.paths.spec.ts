// A documents-only project walks the wizard to "Open project": the real shell, store and tracker
// data service, so every tracker request the walk makes is seen.
import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute, convertToParamMap, Router, RouterLink } from '@angular/router';
import { BehaviorSubject } from 'rxjs';

import { TrackerDataService } from '../../../core/data/tracker-data.service';
import { provideApi } from '../../../core/http/api-client';
import { API_BASE_PATH } from '../../../core/http/api-origin';
import { SessionStore } from '../../../core/session/session.store';
import { JSON_HEADERS, takeRequest } from '../../../shared/testing/http-data.testing';
import {
  OnboardingProgressService,
  type OnboardingProgress,
} from '../data/onboarding-progress.service';
import { OnboardingStore } from '../onboarding.store';
import { PROJECT } from '../onboarding.store.test-support';
import { provideDesktopOnboardingViewport } from '../onboarding-viewport.testing';
import { ConnectCiPage } from '../steps/connect-ci.page';
import { CreateProjectPage } from '../steps/create-project.page';
import { EnableCollectionPage } from '../steps/enable-collection.page';
import { OnboardingReportCompareComponent } from '../report-compare/report-compare.component';
import { OnboardingSampleRunComponent } from '../sample-run/sample-run.component';
import { OnboardingShellComponent } from './onboarding-shell.component';
import {
  ConnectCiStub,
  CreateProjectStub,
  EnableCollectionStub,
  ReportCompareStub,
  SampleRunStub,
  ShellRouterLinkStub,
  finishedRouter,
} from './onboarding-shell.spec-support';

const BASE = `${location.origin}${API_BASE_PATH}`;
const RESUMED: OnboardingProgress = {
  project: PROJECT,
  done: { 1: true, 2: false, 3: false, 4: false, 5: false },
  activation: { kind: 'none' },
  sampleRun: null,
  currentStep: 3,
};

describe('onboarding documents-only path', () => {
  let fixture: ComponentFixture<OnboardingShellComponent>;
  let root: HTMLElement;
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [OnboardingShellComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideDesktopOnboardingViewport(),
        provideApi(BASE),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
        TrackerDataService,
        OnboardingStore,
        { provide: OnboardingProgressService, useValue: { load: () => Promise.resolve(RESUMED) } },
        { provide: SessionStore, useValue: { has: () => true, currentOrg: () => null } },
        { provide: Router, useValue: finishedRouter() },
        {
          provide: ActivatedRoute,
          useValue: {
            pathFromRoot: [
              { paramMap: new BehaviorSubject(convertToParamMap({ orgId: 'o-1' })) },
              { paramMap: new BehaviorSubject(convertToParamMap({ projectId: PROJECT.id })) },
            ],
          },
        },
      ],
    })
      .overrideDirective(ShellRouterLinkStub, { set: { selector: '[routerLink]' } })
      .overrideComponent(OnboardingShellComponent, {
        remove: {
          imports: [
            CreateProjectPage,
            ConnectCiPage,
            EnableCollectionPage,
            OnboardingSampleRunComponent,
            OnboardingReportCompareComponent,
            RouterLink,
          ],
        },
        add: {
          imports: [
            CreateProjectStub,
            ConnectCiStub,
            EnableCollectionStub,
            SampleRunStub,
            ReportCompareStub,
            ShellRouterLinkStub,
          ],
        },
      })
      .compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(OnboardingShellComponent);
    root = fixture.nativeElement as HTMLElement;
    await fixture.whenStable();
  });
  afterEach(() => http.verify());

  async function press(testId: string): Promise<void> {
    root.querySelector<HTMLElement>(`[data-testid="${testId}"]`)?.click();
    await fixture.whenStable();
  }

  it('reads connections once, sends nothing else and reaches Open project', async () => {
    http.expectNone(() => true);
    // The read stays in flight until flushed, so this click cannot wait for stability.
    root.querySelector<HTMLElement>('[data-testid="onboarding-select-step-2"]')?.click();
    fixture.detectChanges();
    const request = await takeRequest(http, (candidate) => candidate.url.startsWith(BASE));
    expect(request.request.method).toBe('GET');
    expect(request.request.url).toBe(`${BASE}/projects/${PROJECT.id}/tracker-connections`);
    request.flush(JSON.stringify({ items: [] }), { headers: JSON_HEADERS });
    await fixture.whenStable();

    await press('onboarding-source-documents');
    await press('onboarding-next');
    await press('onboarding-skip');
    await press('onboarding-skip');
    const enable = fixture.debugElement.query(By.directive(EnableCollectionStub))
      .componentInstance as EnableCollectionStub;
    enable.activationConfirmed.emit({
      project_id: PROJECT.id,
      policy_revision_id: 'policy-revision-1',
      hash: 'sha256:confirmed',
      mode: 'advisory',
      activated_by: 'member-1',
      activated_at: '2026-11-04T12:00:00Z',
    });
    await fixture.whenStable();

    const open = root.querySelector('[data-testid="onboarding-complete"]');
    expect(open).not.toBeNull();
    const store = TestBed.inject(OnboardingStore);
    expect(store.done()).toEqual({ 1: true, 2: false, 3: false, 4: false, 5: true });
    expect(store.currentStep()).toBe('enabled');
    http.expectNone(() => true);
  });
});
