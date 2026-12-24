import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import type { OnboardingProgress } from '../data/onboarding-progress.service';
import { PROJECT, runState } from '../onboarding.store.test-support';

import { StepPendingComponent } from './step-pending.component';

describe('StepPendingComponent', () => {
  it('renders one neutral localized panel without a mutation or invented verdict', async () => {
    await TestBed.configureTestingModule({
      imports: [StepPendingComponent],
      providers: [provideZonelessChangeDetection()],
    }).compileComponents();
    const fixture = TestBed.createComponent(StepPendingComponent);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelectorAll('[data-testid="onboarding-step-pending"]')).toHaveLength(1);
    expect(root.textContent).toContain('This step is not available yet');
    expect(root.textContent).toContain('Viewing a step does not complete it.');
    expect(root.textContent).not.toMatch(/\bPASS\b|\bFAIL\b|enabled and collecting/i);
    expect(root.querySelector('button, input, [role="button"]')).toBeNull();
    const panel = root.querySelector('[data-testid="onboarding-step-pending"]');
    expect(panel?.getAttribute('data-slot')).toBe('alert');
    expect(panel?.getAttribute('role')).toBe('note');
    expect(root.querySelector('[data-slot="alert-title"]')?.textContent).toContain(
      'not available yet',
    );
    expect(root.querySelector('[tabindex]')).toBeNull();
  });

  async function recorded(run = runState('run-1', 'evidence-1'), runsOpen = true) {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [StepPendingComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: ENTRY_ACTIVE, useValue: () => runsOpen },
      ],
    }).compileComponents();
    const fixture = TestBed.createComponent(StepPendingComponent);
    fixture.componentRef.setInput('orgId', PROJECT.org_id);
    fixture.componentRef.setInput('progress', {
      project: PROJECT,
      sampleRun: run,
      activation: { kind: 'none' },
      done: { 1: true, 2: false, 3: true, 4: true, 5: false },
      currentStep: 5,
    } satisfies OnboardingProgress);
    await fixture.whenStable();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  it('shows server records and a scoped Runs link', async () => {
    const { root } = await recorded();
    expect(root.textContent).toContain('Recorded setup progress');
    expect(root.textContent).toContain('run-1');
    expect(root.textContent).toContain('evidence-1');
    expect(root.textContent).not.toContain('This step is not available yet');
    expect(root.querySelector('a')?.getAttribute('href')).toBe('/orgs/o-1/projects/p-1/runs');
    expect(root.querySelector('a')?.textContent?.trim()).toBe('Open Runs');
    expect(root.querySelector('button, input')).toBeNull();
    expect(root.textContent).toContain('does not display a report comparison');
  });

  it('does not invent an evidence revision for a run still collecting', async () => {
    const { root } = await recorded(runState('run-1', null));
    expect(root.textContent).toContain('No evidence revision is recorded');
    expect(root.textContent).toContain('run-1');
    expect(root.textContent).not.toContain('Evidence revision ID');
    expect(root.querySelector('a')).not.toBeNull();
  });

  it.each([
    ['evidence-1', 'has recorded an evidence revision'],
    [null, 'No evidence revision is recorded'],
  ])('names no Runs screen the build does not serve (revision %s)', async (revision, said) => {
    const { root } = await recorded(runState('run-1', revision), false);
    expect(root.textContent).toContain(said);
    expect(root.textContent).toContain('run-1');
    expect(root.textContent).not.toMatch(/open Runs/i);
    expect(root.querySelector('a')).toBeNull();
  });

  it('does not tell the compare step to start a run when CI was skipped', async () => {
    const { fixture, root } = await recorded();
    fixture.componentRef.setInput('progress', {
      project: PROJECT,
      sampleRun: null,
      activation: { kind: 'none' },
      done: { 1: true, 2: false, 3: false, 4: false, 5: false },
      currentStep: 4,
    } satisfies OnboardingProgress);
    await fixture.whenStable();
    expect(root.textContent).toContain('no reports to compare');
    expect(root.textContent).toContain('you can finish setup without it');
    expect(root.textContent).not.toContain('sample run');
    expect(root.querySelector('a, button')).toBeNull();

    fixture.componentRef.setInput('progress', null);
    await fixture.whenStable();
    expect(root.textContent).toContain('Viewing a step does not complete it.');
    expect(root.querySelector('a')).toBeNull();
  });
});
