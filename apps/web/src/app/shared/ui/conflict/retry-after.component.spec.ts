// State sheet: docs/design/web/state-sheet.md#429-retry-after-indicator
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { clearTranslations, loadTranslations } from '@angular/localize';
import { Xliff1TranslationParser } from '@angular/localize/tools';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { RetryAfterComponent } from './retry-after.component';

function vietnameseMessages(): Record<string, string> {
  const file = resolve('src/locale/messages.vi.xlf');
  const contents = readFileSync(file, 'utf8');
  const parser = new Xliff1TranslationParser();
  const analysis = parser.analyze(file, contents);
  if (!analysis.canParse) throw new Error('Expected a Vietnamese XLIFF catalogue');
  const bundle = parser.parse(file, contents, analysis.hint);
  const translations: Record<string, { text: string }> = bundle.translations;
  return Object.fromEntries(Object.entries(translations).map(([id, t]) => [id, t.text]));
}

const sentences = {
  en: {
    known: 'Retry after: 30 s',
    unknown: 'The server did not say how long to wait',
    eligible: 'You can retry now.',
    waiting: 'Retry available after the wait',
  },
  vi: {
    known: 'Thử lại sau: 30 giây',
    unknown: 'Máy chủ chưa cho biết thời gian cần chờ',
    eligible: 'Bạn có thể thử lại ngay.',
    waiting: 'Có thể thử lại sau khi chờ',
  },
};

const statusCases = (['en', 'vi'] as const).flatMap((locale) =>
  (['known', 'unknown'] as const).flatMap((interval) =>
    (['eligible', 'waiting'] as const).map((retry) => ({ locale, interval, retry })),
  ),
);

describe('RetryAfterComponent', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [RetryAfterComponent],
      providers: [provideZonelessChangeDetection()],
    })
      // A compiled view keeps the messages of its first render, which another spec file sharing
      // this worker may already have made in English. The empty override forces a new one.
      .overrideComponent(RetryAfterComponent, {})
      .compileComponents();
  });

  afterEach(() => {
    clearTranslations();
    TestBed.resetTestingModule();
    vi.useRealTimers();
  });

  function render(seconds: number | null = 30, eligible = false) {
    const fixture = TestBed.createComponent(RetryAfterComponent);
    fixture.componentRef.setInput('retryAfterSeconds', seconds);
    fixture.componentRef.setInput('retryEligible', eligible);
    fixture.componentRef.setInput('code', 'rate_limited');
    fixture.componentRef.setInput('requestId', 'request-429');
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const button = root.querySelector('button');
    if (!button) throw new Error('Expected native retry button');
    return { fixture, root, button };
  }

  it.each(statusCases)(
    'separates the status sentences by one space: $locale, $interval interval, $retry',
    ({ locale, interval, retry }) => {
      if (locale === 'vi') loadTranslations(vietnameseMessages());
      const { root } = render(interval === 'known' ? 30 : null, retry === 'eligible');
      // Collapse as `white-space: normal` renders it; a translated span may pad its own text.
      const status = root.querySelector('[role="status"]')?.textContent?.replace(/\s+/g, ' ');
      expect(status?.trim()).toBe(`${sentences[locale][interval]} ${sentences[locale][retry]}`);
    },
  );

  it('shows the supplied interval and original error context without automatic retry', () => {
    const { fixture, root, button } = render();
    const retry = vi.fn();
    fixture.componentInstance.retry.subscribe(retry);
    expect(root.querySelector('h2')?.textContent).toBe('429 · Rate limited');
    expect(root.textContent).toContain('Retry after: 30 s');
    expect(root.textContent).toContain('rate_limited');
    expect(root.textContent).toContain('request-429');
    expect(button.type).toBe('button');
    expect(button.hasAttribute('hlmBtn')).toBe(true);
    expect(button.disabled).toBe(true);
    expect(button.textContent).toContain('Retry available after the wait');
    button.click();
    expect(retry).not.toHaveBeenCalled();
  });

  it('renders the supplied unavailable kind without mislabeling a 503 as rate limited', () => {
    const { fixture, root, button } = render(30, true);
    const retry = vi.fn();
    fixture.componentInstance.retry.subscribe(retry);
    fixture.componentRef.setInput('kind', 'unavailable');
    fixture.componentRef.setInput('code', 'unavailable');
    fixture.detectChanges();
    expect(root.querySelector('h2')?.textContent?.trim()).toBe('503 · Service unavailable');
    expect(root.textContent).not.toContain('429 · Rate limited');
    expect(root.textContent).toContain('Retry after: 30 s');
    expect(button.disabled).toBe(false);
    expect(retry).not.toHaveBeenCalled();
    fixture.componentRef.setInput('kind', 'rate_limited');
    fixture.detectChanges();
    expect(root.querySelector('h2')?.textContent).toBe('429 · Rate limited');
  });

  it('stays disabled until supplied eligibility changes, then emits exactly once per activation', () => {
    const { fixture, root, button } = render();
    const retry = vi.fn();
    fixture.componentInstance.retry.subscribe(retry);
    button.click();
    expect(retry).not.toHaveBeenCalled();
    fixture.componentRef.setInput('retryEligible', true);
    fixture.detectChanges();
    expect(button.disabled).toBe(false);
    expect(button.textContent?.trim()).toBe('Retry');
    expect(root.querySelector('[role="status"]')?.textContent).toContain('You can retry now.');
    button.click();
    expect(retry).toHaveBeenCalledTimes(1);
    fixture.detectChanges();
    expect(retry).toHaveBeenCalledTimes(1);
  });

  it('shows busy text and natively disables retry without changing the interval announcement', () => {
    const { fixture, root, button } = render(30, true);
    const retry = vi.fn();
    fixture.componentInstance.retry.subscribe(retry);
    const status = root.querySelector('[role="status"]');
    if (!status) throw new Error('Expected interval status');
    const observer = new MutationObserver(() => undefined);
    observer.observe(status, {
      subtree: true,
      childList: true,
      characterData: true,
      attributes: true,
    });
    const before = status.textContent;
    fixture.componentRef.setInput('busy', true);
    fixture.componentRef.setInput('code', 'quota_exceeded');
    fixture.detectChanges();
    expect(button.disabled).toBe(true);
    expect(button.getAttribute('aria-busy')).toBe('true');
    expect(button.textContent).toContain('Retrying…');
    button.click();
    expect(retry).not.toHaveBeenCalled();
    expect(status.textContent).toBe(before);
    expect(observer.takeRecords()).toEqual([]);
    observer.disconnect();
    fixture.componentRef.setInput('busy', false);
    fixture.detectChanges();
    expect(button.disabled).toBe(false);
  });

  it.each([null, -1, Number.NaN, Number.POSITIVE_INFINITY])(
    'uses missing-interval copy without inventing a duration for %s',
    (seconds) => {
      const { root, button } = render(seconds, true);
      expect(root.textContent).toContain('The server did not say how long to wait');
      expect(root.textContent).not.toContain('0 seconds');
      expect(root.textContent).not.toContain('Retry after:');
      expect(button.disabled).toBe(false);
    },
  );

  it('uses one polite atomic status updated only for supplied interval or eligibility changes', () => {
    const { fixture, root } = render();
    const status = root.querySelector('[role="status"]');
    expect(root.querySelectorAll('[aria-live]')).toHaveLength(1);
    expect(status?.getAttribute('aria-live')).toBe('polite');
    expect(status?.getAttribute('aria-atomic')).toBe('true');
    fixture.componentRef.setInput('retryAfterSeconds', 90);
    fixture.detectChanges();
    expect(status?.textContent).toContain('Retry after: 90 s');
    fixture.componentRef.setInput('retryEligible', true);
    fixture.detectChanges();
    expect(status?.textContent).toContain('You can retry now.');
    expect(status?.textContent).not.toContain('Retry available after the wait');
  });

  it('does not count down the supplied interval or retry automatically after control initialization', async () => {
    vi.useFakeTimers();
    const { fixture, root } = render(30, true);
    const retry = vi.fn();
    fixture.componentInstance.retry.subscribe(retry);
    // Helm's initial render schedules one-shot control work, not a retry countdown.
    await vi.runAllTimersAsync();
    expect(vi.getTimerCount()).toBe(0);
    vi.advanceTimersByTime(60_000);
    fixture.detectChanges();
    expect(vi.getTimerCount()).toBe(0);
    expect(root.textContent).toContain('Retry after: 30 s');
    expect(retry).not.toHaveBeenCalled();
  });

  it('renders error codes and request ids as text without creating markup', () => {
    const { fixture, root } = render(null, true);
    fixture.componentRef.setInput('code', '<img src=x>');
    fixture.componentRef.setInput('requestId', '<script>request</script>');
    fixture.detectChanges();
    expect(root.textContent).toContain('<img src=x>');
    expect(root.textContent).toContain('<script>request</script>');
    expect(root.querySelector('img, script')).toBeNull();
    fixture.componentRef.setInput('code', null);
    fixture.componentRef.setInput('requestId', null);
    fixture.detectChanges();
    expect(root.querySelectorAll('dt')).toHaveLength(0);
  });

  it('lets the waiting recovery label reflow and grow without changing eligibility', () => {
    const { button, root } = render(30, false);
    for (const token of ['h-auto', 'max-w-full', 'whitespace-normal']) {
      expect(button.classList.contains(token)).toBe(true);
    }
    expect(button.disabled).toBe(true);
    expect(button.textContent).toContain('Retry available after the wait');
    expect(root.classList.contains('min-w-0')).toBe(true);
  });
});
