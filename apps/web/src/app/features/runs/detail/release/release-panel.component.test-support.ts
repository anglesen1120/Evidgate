// Shared harness for the release panel specs: one release fixture, the digest selectors and `render`.

import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, vi } from 'vitest';

import type { ApiError } from '../../../../core/http/api-error';
import { stubLayoutApis } from '../../../../shared/testing/layout.testing';
import { ReleasePanelComponent } from './release-panel.component';
import type { ReleaseDetailViewModel, ReleaseStatus } from './release-summary';

export const RUN_ID = '018f0000-0000-7000-8000-000000000071';
export const OTHER_RUN = '018f0000-0000-7000-8000-000000000072';
export const UNBOUND_RUN = '018f0000-0000-7000-8000-000000000073';
export const digest = (character: string): string => `sha256:${character.repeat(64)}`;

export const RELEASE: ReleaseDetailViewModel = {
  releaseId: 'rel-1',
  name: 'Web 2026.11',
  state: 'active',
  version: 2,
  components: [
    {
      componentKey: 'api',
      label: null,
      digest: digest('1'),
      environmentRevisionId: 'env-api-3',
    },
    {
      componentKey: 'web',
      label: null,
      digest: digest('2'),
      environmentRevisionId: 'env-web-3',
    },
  ],
  boundRuns: [
    { runId: OTHER_RUN, componentKey: 'api' },
    { runId: RUN_ID, componentKey: 'web' },
  ],
};

export const FAILURE: ApiError = {
  kind: 'unavailable',
  status: 503,
  code: 'unavailable',
  message: 'Release read unavailable.',
  requestId: '3f2b9d54-0d7e-4c1a-9a2e-6b0f5c7d81c4',
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

export const WAIT_FAILURE: ApiError = {
  ...FAILURE,
  kind: 'rate_limited',
  status: 429,
  code: 'rate_limited',
  retryAfterSeconds: 30,
};

interface PanelInputs {
  releases?: readonly { releaseId: string; name: string | null }[];
  selectedReleaseId?: string | null;
  release?: ReleaseDetailViewModel | null;
  status?: ReleaseStatus;
  error?: ApiError | null;
  retryEligible?: boolean;
}

export function fullDigest(row: ParentNode): string | null {
  return (
    row.querySelector(
      '[data-release-digest] .identifier-accessible bdi, [data-release-digest] code.full-value bdi',
    )?.textContent ?? null
  );
}

export function digestCopy(row: ParentNode): HTMLButtonElement | null {
  return row.querySelector('[data-release-digest] app-copy-value-button button');
}

export function setUpReleasePanel(): void {
  beforeEach(() => {
    stubLayoutApis();
    TestBed.configureTestingModule({
      imports: [ReleasePanelComponent],
      providers: [provideZonelessChangeDetection()],
    });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    TestBed.resetTestingModule();
  });
}

export async function renderReleasePanel(overrides: Partial<PanelInputs> = {}) {
  const inputs: PanelInputs = {
    releases: overrides.releases ?? [{ releaseId: 'rel-1', name: RELEASE.name }],
    selectedReleaseId: overrides.selectedReleaseId ?? 'rel-1',
    release: overrides.release === undefined ? RELEASE : overrides.release,
    status: overrides.status ?? 'ready',
    error: overrides.error === undefined ? null : overrides.error,
    retryEligible: overrides.retryEligible ?? false,
  };
  const fixture = TestBed.createComponent(ReleasePanelComponent);
  fixture.componentRef.setInput('runId', RUN_ID);
  fixture.componentRef.setInput('releases', inputs.releases);
  fixture.componentRef.setInput('selectedReleaseId', inputs.selectedReleaseId);
  fixture.componentRef.setInput('release', inputs.release);
  fixture.componentRef.setInput('status', inputs.status);
  fixture.componentRef.setInput('error', inputs.error);
  fixture.componentRef.setInput('retryEligible', inputs.retryEligible);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement };
}
