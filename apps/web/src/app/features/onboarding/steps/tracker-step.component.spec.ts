// Step 2 over the real tracker data service: what it reads, what it shows for each answer, and
// that choosing a source never writes anything.
import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import {
  TrackerDataService,
  type TrackerConnectionDto,
} from '../../../core/data/tracker-data.service';
import { provideApi } from '../../../core/http/api-client';
import { API_BASE_PATH } from '../../../core/http/api-origin';
import { JSON_HEADERS, takeRequest } from '../../../shared/testing/http-data.testing';
import { TrackerStepComponent } from './tracker-step.component';

const BASE = `${location.origin}${API_BASE_PATH}`;
const CONNECTIONS = `${BASE}/projects/project-1/tracker-connections`;

class StepHarness extends ComponentHarness {
  static hostSelector = 'app-onboarding-tracker-step';
  readonly jira = this.locatorFor('[data-testid="onboarding-source-jira_cloud"]');
  readonly linear = this.locatorFor('[data-testid="onboarding-source-linear"]');
  readonly documents = this.locatorFor('[data-testid="onboarding-source-documents"]');
  readonly pills = this.locatorForAll('[data-source-state]');
  readonly link = this.locatorForOptional('[data-testid="onboarding-source-link"]');
  readonly error = this.locatorForOptional('[data-testid="onboarding-source-error"]');
  readonly ciToggle = this.locatorFor('[data-testid="onboarding-ci-toggle"]');
}

type Connection = Pick<TrackerConnectionDto, 'id' | 'provider' | 'state'>;

function connection(provider: Connection['provider'], state: Connection['state']): Connection {
  return { id: `${provider}-${state}`, provider, state };
}

describe('onboarding tracker step', () => {
  let fixture: ComponentFixture<TrackerStepComponent>;
  let http: HttpTestingController;
  let root: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TrackerStepComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        provideApi(BASE),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
        TrackerDataService,
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  // A read in flight keeps the app unstable, so anything that waits for stability (a harness
  // included) comes after the answer.
  function mount(active = true): void {
    fixture = TestBed.createComponent(TrackerStepComponent);
    fixture.componentRef.setInput('orgId', 'org-1');
    fixture.componentRef.setInput('projectId', 'project-1');
    fixture.componentRef.setInput('active', active);
    root = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
  }

  async function answer(items: readonly Connection[]): Promise<void> {
    const request = await takeRequest(http, CONNECTIONS);
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify({ items }), { headers: JSON_HEADERS });
    await fixture.whenStable();
  }

  function harness(): Promise<StepHarness> {
    return TestbedHarnessEnvironment.harnessForFixture(fixture, StepHarness);
  }

  it('selects documents only when nothing is connected, and writes nothing when chosen', async () => {
    mount();
    await answer([]);
    const step = await harness();
    expect(await (await step.documents()).getProperty('checked')).toBe(true);
    expect(await step.pills()).toHaveLength(0);
    expect(await step.link()).toBeNull();

    await (await step.jira()).click();
    expect(await (await step.link())?.getAttribute('href')).toMatch(
      /\/orgs\/org-1\/projects\/project-1\/trackers$/,
    );
    await (await step.documents()).click();
    expect(await step.link()).toBeNull();
    http.expectNone(() => true);
  });

  it.each([
    ['jira_cloud', 'jira'],
    ['linear', 'linear'],
  ] as const)('shows a connected %s as selected and connected', async (provider, radio) => {
    mount();
    await answer([connection(provider, 'active')]);
    const step = await harness();
    expect(await (await step[radio]()).getProperty('checked')).toBe(true);
    const pills = await step.pills();
    expect(pills).toHaveLength(1);
    expect(await pills[0]?.getAttribute('data-source-state')).toBe('active');
    expect(await (await step.link())?.text()).toBe('Open Integrations');
  });

  it('prefers the working connection over one that needs a reconnect', async () => {
    mount();
    await answer([connection('jira_cloud', 'needs_reauth'), connection('linear', 'active')]);
    const step = await harness();
    expect(await (await step.linear()).getProperty('checked')).toBe(true);
    await (await step.jira()).click();
    expect(await (await step.link())?.text()).toBe('Reconnect Jira Cloud');
  });

  it('treats a disconnected or unfinished connection as no connection', async () => {
    mount();
    await answer([connection('jira_cloud', 'disconnected')]);
    const step = await harness();
    expect(await (await step.documents()).getProperty('checked')).toBe(true);
    expect(await step.pills()).toHaveLength(0);
  });

  it('keeps the choices usable while loading and after a failed read, then retries', async () => {
    mount();
    const request = await takeRequest(http, CONNECTIONS);
    fixture.detectChanges();
    expect(root.querySelector('[data-testid="onboarding-source-loading"]')?.textContent).toContain(
      'Checking tracker connections',
    );
    request.flush('{}', { status: 503, statusText: 'Unavailable', headers: JSON_HEADERS });
    await fixture.whenStable();
    const step = await harness();
    expect(await step.error()).not.toBeNull();
    expect(await (await step.documents()).getProperty('checked')).toBe(true);

    root.querySelector<HTMLButtonElement>('[data-testid="onboarding-source-retry"]')?.click();
    await answer([connection('linear', 'active')]);
    expect(await step.error()).toBeNull();
    expect(await (await step.linear()).getProperty('checked')).toBe(true);
  });

  it('says access is missing on a 403 and offers neither a retry nor a connect link', async () => {
    mount();
    const request = await takeRequest(http, CONNECTIONS);
    request.flush('{}', { status: 403, statusText: 'Forbidden', headers: JSON_HEADERS });
    await fixture.whenStable();
    const step = await harness();
    expect(await (await step.error())?.text()).toContain('do not have access');
    expect(root.querySelector('[data-testid="onboarding-source-retry"]')).toBeNull();
    expect(await (await step.documents()).getProperty('checked')).toBe(true);
    await (await step.jira()).click();
    expect(await step.link()).toBeNull();
    await (await step.documents()).click();
    expect(await (await step.documents()).getProperty('checked')).toBe(true);
  });

  it('keeps a choice made while the connections were still loading', async () => {
    mount();
    const request = await takeRequest(http, CONNECTIONS);
    fixture.detectChanges();
    root.querySelector<HTMLInputElement>('[data-testid="onboarding-source-linear"]')?.click();
    request.flush(JSON.stringify({ items: [connection('jira_cloud', 'active')] }), {
      headers: JSON_HEADERS,
    });
    await fixture.whenStable();
    const step = await harness();
    expect(await (await step.linear()).getProperty('checked')).toBe(true);
    expect(await (await step.jira()).getProperty('checked')).toBe(false);
  });

  it('reads only while viewed, and again on the next visit', async () => {
    mount(false);
    http.expectNone(() => true);
    fixture.componentRef.setInput('active', true);
    fixture.detectChanges();
    await answer([]);
    fixture.componentRef.setInput('active', false);
    fixture.detectChanges();
    fixture.componentRef.setInput('active', true);
    fixture.detectChanges();
    await answer([connection('jira_cloud', 'active')]);
    const step = await harness();
    expect(await (await step.jira()).getProperty('checked')).toBe(true);
  });

  it('keeps the CI section collapsed until opened', async () => {
    mount();
    await answer([]);
    expect(
      (fixture.nativeElement as HTMLElement).querySelector('#onboarding-ci-title')?.tagName,
    ).toBe('H3');
    const toggle = await (await harness()).ciToggle();
    expect(await toggle.getAttribute('aria-expanded')).toBe('false');
    expect(fixture.componentInstance.ciOpen()).toBe(false);
    await toggle.click();
    expect(await toggle.getAttribute('aria-expanded')).toBe('true');
    expect(fixture.componentInstance.ciOpen()).toBe(true);
    fixture.componentRef.setInput('projectId', 'project-2');
    fixture.detectChanges();
    expect(fixture.componentInstance.ciOpen()).toBe(false);
    const next = await takeRequest(http, `${BASE}/projects/project-2/tracker-connections`);
    next.flush(JSON.stringify({ items: [] }), { headers: JSON_HEADERS });
  });
});
