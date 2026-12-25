import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { releaseViewOf } from '../data/release-model';
import { ReleaseBindingMatrixComponent } from './release-binding-matrix.component';
import { missing, releaseDecision, releaseDetail, evaluated } from './release-view.testing';

class MatrixHarness extends ComponentHarness {
  static hostSelector = 'app-release-binding-matrix';
  readonly rows = this.locatorForAll('[data-row-id]');
  readonly apiRuns = this.locatorForAll('[data-row-id="api"] [data-bound-run]');
  readonly counted = this.locatorForAll('[data-row-id="api"] [data-counted]');
  readonly footer = this.locatorFor('footer');
}

const TWO_RUNS = releaseDetail({
  bound_runs: [
    { run_id: 'run-api-0', component_key: 'api', bound_at: '2026-12-01T00:00:01Z' },
    { run_id: 'run-api-1', component_key: 'api', bound_at: '2026-12-01T00:00:02Z' },
  ],
});

describe('ReleaseBindingMatrixComponent', () => {
  provideLayoutTestStubs();

  async function render(filter = '') {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const view = releaseViewOf(
      TWO_RUNS,
      releaseDecision({
        completeness: 'incomplete',
        components: [evaluated('api'), missing('web')],
      }),
    );
    const fixture = TestBed.createComponent(ReleaseBindingMatrixComponent);
    fixture.componentRef.setInput('releaseId', 'rel-1');
    fixture.componentRef.setInput('components', view.components);
    fixture.componentRef.setInput('availability', 'ready');
    fixture.componentRef.setInput('filter', filter);
    fixture.detectChanges();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, MatrixHarness);
  }

  it('lists every bound run and marks only the counted one with its evidence revision', async () => {
    const matrix = await render();
    expect(await matrix.apiRuns()).toHaveLength(2);
    const counted = await matrix.counted();
    expect(counted).toHaveLength(1);
    expect(await counted[0]!.text()).toContain('Evidence revision 2');
  });

  it('narrows by component and keeps the total visible', async () => {
    const matrix = await render('AP');
    expect(await matrix.rows()).toHaveLength(1);
    expect(await (await matrix.footer()).text()).toContain('Showing 1 of 2');
  });

  it('shows no row for a filter that matches nothing', async () => {
    const matrix = await render('nothing');
    expect(await matrix.rows()).toHaveLength(0);
    expect(await (await matrix.footer()).text()).toContain('Showing 0 of 2');
  });
});
