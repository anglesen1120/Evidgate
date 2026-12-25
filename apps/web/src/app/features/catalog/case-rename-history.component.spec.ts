import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { CaseDetailDto } from '@evidgate/sdk';
import { CaseListDataService } from '../../core/data/case-list-data.service';
import { ApiRequestError } from '../../core/http/api-error';
import detailDocument from '../../../../../../fixtures/web-api/catalog-case-detail/input.json';
import { CaseRenameHistoryComponent } from './case-rename-history.component';

const DETAIL = detailDocument.body as CaseDetailDto;
const REFUSED = new ApiRequestError({
  kind: 'unavailable',
  status: 503,
  code: 'unavailable',
  message: 'The case record is unavailable.',
  requestId: 'request-9',
  retryable: true,
  retryAfterSeconds: null,
  details: [],
});

class RenameHarness extends ComponentHarness {
  static hostSelector = 'app-case-rename-history';
  readonly moves = this.locatorForAll('[data-catalog-rename]');
  readonly retry = this.locatorFor('app-inline-feedback button');
  readonly buttons = this.locatorForAll('button');
  async text(): Promise<string> {
    return (await this.host()).text();
  }
}

describe('Catalog rename history', () => {
  const detail = vi.fn<CaseListDataService['detail']>();

  beforeEach(() => {
    detail.mockReset();
    TestBed.configureTestingModule({
      imports: [CaseRenameHistoryComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: CaseListDataService, useValue: { detail } },
      ],
    });
  });

  async function render(): Promise<RenameHarness> {
    const fixture = TestBed.createComponent(CaseRenameHistoryComponent);
    fixture.componentRef.setInput('caseId', DETAIL.case.id);
    await fixture.whenStable();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, RenameHarness);
  }

  it('lists every recorded move with both paths and the commit that moved it', async () => {
    detail.mockResolvedValue(DETAIL);
    const harness = await render();
    expect(detail).toHaveBeenCalledWith(DETAIL.case.id, expect.any(AbortSignal));
    expect(await harness.moves()).toHaveLength(1);
    const text = await harness.text();
    for (const fact of ['tests/receipt.spec.ts', 'tests/checkout.spec.ts', '9af317c'])
      expect(text).toContain(fact);
    expect(text).toContain('not the stable identity');
  });

  it('says nothing moved rather than leaving the section blank', async () => {
    detail.mockResolvedValue({ ...DETAIL, renames: [] });
    const harness = await render();
    expect(await harness.moves()).toHaveLength(0);
    expect(await harness.text()).toContain('No moved test file is recorded');
  });

  it('offers no retry for a refusal that cannot be retried', async () => {
    detail.mockRejectedValue(
      new ApiRequestError({ ...REFUSED.error, kind: 'forbidden', status: 403, retryable: false }),
    );
    const harness = await render();
    expect(await harness.text()).toContain('request-9');
    expect(await harness.buttons()).toHaveLength(0);
  });

  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)(
    'holds Retry after a %s refusal until the server wait is over',
    async (kind, status) => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
      try {
        detail
          .mockRejectedValueOnce(
            new ApiRequestError({ ...REFUSED.error, kind, status, retryAfterSeconds: 30 }),
          )
          .mockResolvedValue(DETAIL);
        const harness = await render();
        const retry = await harness.retry();
        expect(await retry.getProperty('disabled')).toBe(true);
        expect(await harness.text()).toContain('Retry after: 30 s');
        await vi.advanceTimersByTimeAsync(29_000);
        expect(await retry.getProperty('disabled')).toBe(true);
        await vi.advanceTimersByTimeAsync(1_000);
        expect(await retry.getProperty('disabled')).toBe(false);
        await retry.click();
        expect(await harness.moves()).toHaveLength(1);
        expect(detail).toHaveBeenCalledTimes(2);
      } finally {
        vi.useRealTimers();
      }
    },
  );

  it('keeps a refused read on screen with its request id until Retry succeeds', async () => {
    detail.mockRejectedValueOnce(REFUSED).mockResolvedValue(DETAIL);
    const harness = await render();
    expect(await harness.text()).toContain('request-9');
    expect(await harness.moves()).toHaveLength(0);
    await (await harness.retry()).click();
    expect(await harness.moves()).toHaveLength(1);
    expect(await harness.text()).not.toContain('request-9');
  });
});
