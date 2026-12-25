import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { registerLocaleData } from '@angular/common';
import localeVi from '@angular/common/locales/vi';
import type { ApiError } from '../../core/http/api-error';
import { CREDIT, mount, OverviewHarness, RUN } from './overview.page.test-support';

registerLocaleData(localeVi);

const unavailable: ApiError = {
  kind: 'unavailable',
  status: 503,
  code: 'service_unavailable',
  message: 'Service unavailable.',
  requestId: 'request-credit',
  retryable: true,
  details: [],
  retryAfterSeconds: null,
};

describe('ProjectOverviewPage AI credit', () => {
  it('states the AI credit balance, the monthly ceiling and a missing account in words', async () => {
    const { fixture, store } = mount();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.credit()).text()).toContain(
      '1,240 credits available · 637.5 of 2,000 used this month',
    );
    store.credit.value.set({ ...CREDIT, period_cap_micro: null });
    expect(await (await harness.credit()).text()).toContain('No monthly ceiling');
    store.credit.value.set({
      ...CREDIT,
      balance_micro: null,
      period_spent_micro: null,
      period_cap_micro: null,
      unavailable_reason: 'no_ai_credit_account',
    });
    const text = await (await harness.credit()).text();
    expect(text).toContain('No AI credit account');
    expect(text).not.toContain('0 credits');
  });

  it("prints amounts with the locale's separators without rounding a micro-credit away", async () => {
    const { fixture, store } = mount([RUN], true, true, { locale: 'vi' });
    store.credit.value.set({ ...CREDIT, balance_micro: 1_240_000_001 });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.credit()).text()).toContain(
      '1.240,000001 credits available · 637,5 of 2.000 used this month',
    );
    store.credit.value.set({ ...CREDIT, balance_micro: -500_000 });
    expect(await (await harness.credit()).text()).toContain('-0,5 credits available');
  });

  it('keeps focus on the credit block while a retried read loads', async () => {
    const { fixture, store } = mount();
    store.credit.value.set(undefined);
    store.credit.error.set(unavailable);
    store.credit.reload.mockImplementation(() => {
      store.credit.error.set(null);
      store.credit.loading.set(true);
    });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    await (await harness.creditRetry()).click();
    const block = await harness.credit();
    expect(store.credit.reload).toHaveBeenCalledOnce();
    expect(await block.isFocused()).toBe(true);
    expect(await block.getAttribute('aria-busy')).toBe('true');
  });

  it.each(['failed', 'slow'] as const)(
    'shows a successful credit read while the usage summary is %s',
    async (usage) => {
      const { fixture, store } = mount();
      store.usage.value.set(undefined);
      if (usage === 'failed') store.usage.error.set(unavailable);
      else store.usage.loading.set(true);
      const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
      expect(await (await harness.credit()).text()).toContain('637.5 of 2,000 used this month');
      const summary = await harness.usageSummary();
      expect(await summary.getAttribute('aria-busy')).toBe(String(usage === 'slow'));
      if (usage === 'failed') expect(await summary.text()).toContain('request-credit');
    },
  );
});
