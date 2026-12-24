import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { ReportAnnouncer } from './report-announcer';
import { ReportDocumentViewComponent } from './report-document-view.component';
import {
  HOSTILE_CASE,
  HOSTILE_KEY,
  HOSTILE_LABEL,
  HOSTILE_REQUIREMENT,
  OUTCOMES,
  releasePayload,
} from './report-document.release.testing';
import { parseOk } from './report-document.testing';

class AutomatedResultsHarness extends ComponentHarness {
  static hostSelector = 'app-report-document-view';
  private readonly section = this.locatorFor('[data-report-section="automated_results"]');
  private readonly headings = this.locatorForAll(
    '[data-report-section="automated_results"] h3 bdi',
  );
  private readonly tables = this.locatorForAll('[data-report-section="automated_results"] table');
  private readonly pills = this.locatorForAll(
    '[data-report-section="automated_results"] app-status-pill .status-pill',
  );
  private readonly pillIcons = this.locatorForAll(
    '[data-report-section="automated_results"] app-status-pill .status-pill > hlm-icon',
  );
  private readonly injected = this.locatorForAll('img, script, b, a[href^="http"]');

  async text(): Promise<string> {
    return (await this.section()).text();
  }

  async componentNames(): Promise<string[]> {
    return Promise.all((await this.headings()).map((heading) => heading.text()));
  }

  async tableCount(): Promise<number> {
    return (await this.tables()).length;
  }

  async outcomes(): Promise<{ label: string; success: boolean }[]> {
    return Promise.all(
      (await this.pills()).map(async (pill) => ({
        label: (await pill.text()).trim(),
        success: await pill.hasClass('status-pill--success'),
      })),
    );
  }

  async iconCount(): Promise<number> {
    return (await this.pillIcons()).length;
  }

  async injectedElementCount(): Promise<number> {
    return (await this.injected()).length;
  }
}

async function render(): Promise<AutomatedResultsHarness> {
  TestBed.configureTestingModule({ providers: [ReportAnnouncer] });
  const fixture = TestBed.createComponent(ReportDocumentViewComponent);
  fixture.componentRef.setInput('document', parseOk(releasePayload()));
  return TestbedHarnessEnvironment.harnessForFixture(fixture, AutomatedResultsHarness);
}

describe('ReportDocumentViewComponent automated results', () => {
  it('shows markup-like and formula-like customer text as text', async () => {
    const view = await render();

    const text = await view.text();
    for (const value of [HOSTILE_KEY, HOSTILE_LABEL, HOSTILE_CASE, HOSTILE_REQUIREMENT]) {
      expect(text).toContain(value);
    }
    expect(await view.injectedElementCount()).toBe(0);
  });

  it('names every outcome in words beside an icon, with success only for passed', async () => {
    const view = await render();

    const outcomes = await view.outcomes();
    expect(outcomes.map((outcome) => outcome.label)).toEqual([
      ...OUTCOMES.map(([, label]) => label),
      'Passed',
      'Failed',
    ]);
    expect(outcomes.filter((outcome) => outcome.success).map((outcome) => outcome.label)).toEqual([
      'Passed',
      'Passed',
    ]);
    expect(await view.iconCount()).toBe(outcomes.length);
  });

  it('gives a component without a counted run no table', async () => {
    const view = await render();

    expect(await view.componentNames()).toEqual([HOSTILE_KEY, 'worker']);
    // The counted component's case table is the only one.
    expect(await view.tableCount()).toBe(1);
    expect(await view.text()).toContain('No run was counted for this component');
  });
});
