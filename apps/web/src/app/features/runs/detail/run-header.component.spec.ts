import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import type { RunStateDto } from '@evidgate/sdk';
import { HlmIcon } from '@evidgate/ui/icon';
import { run } from './run-detail-store.fixtures';
import { RunContextComponent } from './run-context.component';
import { RunHeaderComponent } from './run-header.component';

describe('RunHeaderComponent', () => {
  beforeEach(() =>
    TestBed.configureTestingModule({
      imports: [RunHeaderComponent],
      providers: [provideZonelessChangeDetection()],
    }),
  );
  afterEach(() => TestBed.resetTestingModule());

  async function render(value: RunStateDto = run) {
    const fixture = TestBed.createComponent(RunHeaderComponent);
    fixture.componentRef.setInput('run', value);
    await fixture.whenStable();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  async function renderContext(value: RunStateDto) {
    const fixture = TestBed.createComponent(RunContextComponent);
    fixture.componentRef.setInput('run', value);
    await fixture.whenStable();
    return fixture.nativeElement as HTMLElement;
  }

  it('labels four independent summary facts without fabricating an outcome or a decision', async () => {
    const { root } = await render();
    expect(root.querySelectorAll('section[data-slot="card"] dl > div')).toHaveLength(4);
    expect(root.querySelector('section')?.getAttribute('aria-labelledby')).toBe(
      'run-summary-title',
    );
    expect(root.querySelector('#run-summary-title')?.textContent?.trim()).toBe(
      'Stored run decision',
    );
    expect([...root.querySelectorAll('dt')].map((term) => term.textContent?.trim())).toEqual([
      'Evidence completeness',
      'Test outcome',
      'Stored run decision',
      'Evidence revision',
    ]);
    expect(root.querySelector('app-run-state-pill')).not.toBeNull();
    expect(root.querySelector('app-evidence-badge')?.textContent).toContain(
      'Completeness: Unavailable',
    );
    expect(root.querySelector('app-decision-chip, app-outcome-pill')).toBeNull();
    expect(root.querySelector('[data-run-environment]')).toBeNull();
  });

  it('shows the supplied freeze and missing count without inferring a verdict', async () => {
    const { fixture, root } = await render();
    expect(root.querySelector('[data-run-latest-freeze]')).toBeNull();
    fixture.componentRef.setInput('latestSnapshot', {
      revision_no: 3,
      created_at: '2026-10-31T10:30:00Z',
      completeness: 'incomplete',
      missing: ['missing_shard'],
      evaluation_id: null,
    });
    fixture.componentRef.setInput('selectedEvidence', {
      completeness: 'incomplete',
      missing: ['missing_shard'],
    });
    await fixture.whenStable();
    const freeze = root.querySelector('[data-run-latest-freeze]');
    expect(freeze?.textContent).toContain('Latest loaded freeze: 3');
    expect(freeze?.querySelector('time')?.getAttribute('datetime')).toBe('2026-10-31T10:30:00Z');
    expect(root.querySelector('dl')?.textContent).toMatch(/Missing evidence reasons:\s*1/);
    expect(root.querySelector('app-decision-chip, app-outcome-pill')).toBeNull();
    fixture.componentRef.setInput('latestSnapshot', {
      revision_no: 3,
      missing: [],
      created_at: '2026-10-31T10:30:00Z',
    });
    fixture.componentRef.setInput('selectedEvidence', { completeness: 'complete', missing: [] });
    await fixture.whenStable();
    expect(root.querySelector('dl')?.textContent).not.toContain('Missing evidence reasons');
    expect(root.querySelector('[data-run-latest-freeze] time')).not.toBeNull();
  });

  it.each([
    { name: 'no frozen evidence', missing: null, decision: { kind: 'pending' } },
    { name: 'an expired artifact', missing: ['artifact_missing'], decision: { kind: 'pending' } },
    {
      name: 'unparsed results',
      missing: ['unknown_status', 'setup_error'],
      decision: { kind: 'unavailable', cause: 'contract' },
    },
  ] as const)('never reads $name as a pass', async ({ missing, decision }) => {
    const { fixture, root } = await render();
    if (missing !== null) {
      fixture.componentRef.setInput('selectedEvidence', { completeness: 'incomplete', missing });
      fixture.componentRef.setInput('runCompleteness', 'incomplete');
    }
    fixture.componentRef.setInput('decision', decision);
    await fixture.whenStable();
    expect(root.textContent).not.toMatch(/\bPASS\b|\bpassed\b/i);
    expect(root.querySelector('section')?.getAttribute('data-verdict')).toBeNull();
    expect(root.querySelector('dl [data-tone="success"]')).toBeNull();
    expect(root.querySelector('dl .text-\\(--eg-success-fg\\)')).toBeNull();
    const icons = fixture.debugElement
      .queryAll(By.css('section dl'))
      .flatMap((list) => list.queryAll(By.directive(HlmIcon)))
      .map((icon) => (icon.componentInstance as HlmIcon).name());
    expect(icons.length).toBeGreaterThan(0);
    expect(icons.filter((name) => /check|success|pass/i.test(name))).toEqual([]);
    const facts = [...root.querySelectorAll('section dl > div')].map((fact) => [
      fact.querySelector('dt')?.textContent?.trim(),
      fact.querySelector('dd')?.textContent?.replace(/\s+/g, ' ').trim(),
    ]);
    expect(facts.slice(0, 3)).toEqual([
      [
        'Evidence completeness',
        missing === null
          ? 'Completeness: Unavailable'
          : expect.stringContaining('Completeness: Incomplete'),
      ],
      ['Test outcome', 'Unavailable'],
      [
        'Stored run decision',
        decision.kind === 'pending' ? expect.stringContaining('Pending') : 'Unavailable',
      ],
    ]);
  });

  it('keeps incomplete collection explanation and a keyboard-focusable evidence action', async () => {
    const { root, fixture } = await render({ ...run, state: 'incomplete' });
    const viewEvidence = vi.fn();
    fixture.componentInstance.viewEvidence.subscribe(viewEvidence);
    const note = root.querySelector('[data-run-missing-summary]');
    const button = note?.querySelector<HTMLButtonElement>('button');
    expect(note?.textContent).toContain('Collection is incomplete');
    expect(button?.getAttribute('data-slot')).toBe('button');
    expect(button?.classList.contains('min-h-(--eg-control-touch)')).toBe(false);
    for (const prefix of ['max-md', 'pointer-coarse']) {
      expect(button?.classList.contains(`${prefix}:min-h-(--eg-control-touch)`)).toBe(true);
    }
    button?.focus();
    expect(document.activeElement).toBe(button);
    button?.click();
    expect(viewEvidence).toHaveBeenCalledTimes(1);
    expect(note?.textContent).not.toMatch(/PASS|FAIL|missing_shard/);
  });

  it('distinguishes complete, unknown and incomplete evidence without changing run state', async () => {
    const { root, fixture } = await render({ ...run, state: 'complete' });
    expect(root.querySelector('[data-run-missing-summary]')).toBeNull();
    fixture.componentRef.setInput('runCompleteness', 'incomplete');
    await fixture.whenStable();
    expect(root.querySelector('[data-run-missing-summary]')).not.toBeNull();
    expect(root.querySelector('app-run-state-pill')?.textContent).toContain('Complete');
    fixture.componentRef.setInput('runCompleteness', 'complete');
    await fixture.whenStable();
    expect(root.querySelector('[data-run-missing-summary]')).toBeNull();
  });

  it.each([
    ['regular', 'Regular run'],
    ['replay', 'Replay'],
  ] as const)(
    'labels the %s purpose without translating the environment identifier',
    async (purpose, label) => {
      const root = await renderContext({ ...run, purpose });
      expect(root.querySelector('[data-run-purpose]')?.textContent?.trim()).toBe(label);
      expect(root.querySelector('[data-run-environment] bdi')?.textContent).toBe(
        run.environment.environment_key,
      );
    },
  );

  it('presents absent provenance as plain facts, not unavailable statuses', async () => {
    const value: RunStateDto = {
      ...run,
      ref: {
        name: null,
        kind: null,
        pr_number: null,
        head_sha: null,
        base_sha: null,
        trigger_event: null,
        is_fork: false,
      },
      unverified_ref: false,
    };
    const root = await renderContext(value);
    const { root: header } = await render(value);
    expect(root.textContent?.match(/Not provided/g)).toHaveLength(5);
    expect(header.querySelector('[data-run-ref]')?.textContent).toContain('Not provided');
    expect(root.querySelector('[data-run-fork]')?.textContent?.trim()).toBe('No');
    expect(root.textContent).not.toContain('Status unavailable');
    expect(header.querySelector('[data-run-ref] app-status-pill')).toBeNull();
    expect(header.querySelector('app-run-state-pill')).not.toBeNull();
  });

  it('preserves complete provenance in one context card and escapes long untrusted refs', async () => {
    const ref = 'release-'.repeat(80) + '\u202e<script>';
    const value = { ...run, ref: { ...run.ref, name: ref }, unverified_ref: true };
    const root = await renderContext(value);
    const { root: header } = await render(value);
    expect(root.querySelectorAll('[data-slot="card"]')).toHaveLength(1);
    expect(root.querySelector('section')?.getAttribute('aria-labelledby')).toBe(
      'run-environment-title',
    );
    expect(root.querySelector('#run-environment-title')?.textContent).toBe('Execution context');
    expect(header.querySelector('[data-run-id] .identifier-accessible bdi')?.textContent).toBe(
      `Run id: ${run.run_id}`,
    );
    expect(header.querySelector('[data-run-ref] bdi')?.textContent).toBe(
      'release-'.repeat(80) + '⟨U+202E⟩<script>',
    );
    expect(header.querySelector('[data-run-unverified]')).not.toBeNull();
    expect(root.querySelector('[data-run-environment] bdi')?.textContent).toBe(
      run.environment.environment_key,
    );
    expect(root.querySelector('script')).toBeNull();
  });
});
