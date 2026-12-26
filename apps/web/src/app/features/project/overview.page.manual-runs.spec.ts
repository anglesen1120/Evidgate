import type { RunSummary } from '@evidgate/sdk';

import { mount, RUN } from './overview.page.test-support';

describe('ProjectOverviewPage latest manual runs', () => {
  it.each([
    ['shows the latest manual runs', true, 1, 1],
    ['stays away while there is no manual run', true, 0, 0],
    ['stays away without the permission to read them', false, 1, 0],
  ])('%s', async (_case, allowed, count, shown) => {
    const { fixture, store } = mount([RUN], true, allowed);
    const run = {
      run_id: 'mr1',
      name: 'Checkout smoke',
      build_label: '1.4.0',
      state: 'open' as const,
      environment_revision_id: null,
      release_id: null,
      case_count: 2,
      counts: { total: 2, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 1 },
      created_at: '2026-12-20T09:00:00Z',
      closed_at: null,
    };
    store.manualRuns.value.set({ items: count ? [run] : [], next_cursor: null });
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;

    expect(root.querySelectorAll('[data-manual-run-row]')).toHaveLength(shown);
    expect(root.querySelector('[data-dashboard-manual-runs]') !== null).toBe(shown === 1);
  });

  it.each([
    ['first while there is no CI run', [], true],
    ['after the CI runs otherwise', [RUN], false],
  ])('lists a closed manual run %s', async (_case, rows: RunSummary[], leads) => {
    const { fixture, store } = mount(rows);
    store.manualRuns.value.set({
      items: [
        {
          run_id: 'mr1',
          name: 'Checkout smoke',
          build_label: '1.4.0',
          state: 'closed',
          environment_revision_id: null,
          release_id: null,
          case_count: 1,
          counts: { total: 1, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 0 },
          created_at: '2026-12-20T09:00:00Z',
          closed_at: '2026-12-20T10:00:00Z',
        },
      ],
      next_cursor: null,
    });
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;

    const widget = root.querySelector('[data-dashboard-manual-runs]');
    expect(widget?.textContent).toContain('Checkout smoke');
    expect(widget?.textContent).toContain('Closed');
    expect(root.querySelectorAll('[data-dashboard-manual-runs]')).toHaveLength(1);
    expect(root.querySelector('.dashboard-grid > :first-child') === widget).toBe(leads);
  });
});
