import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { ApiError } from '../../../../core/http/api-error';
import { EvidencePanelComponent } from './evidence-panel.component';

function refused(kind: ApiError['kind'], status: number, code: string): ApiError {
  return {
    kind,
    status,
    code,
    message: 'Server message.',
    requestId: 'request-first',
    retryable: kind === 'rate_limited',
    details: [],
    retryAfterSeconds: kind === 'rate_limited' ? 30 : null,
  };
}

describe('EvidencePanelComponent when the first revision read is refused', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [EvidencePanelComponent],
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    });
  });

  async function render(error: ApiError, retryEligible = false) {
    const fixture = TestBed.createComponent(EvidencePanelComponent);
    fixture.componentRef.setInput('revisionsStatus', 'error');
    fixture.componentRef.setInput('revisionsError', error);
    fixture.componentRef.setInput('retryEligible', retryEligible);
    await fixture.whenStable();
    return { fixture, root: fixture.nativeElement as HTMLElement };
  }

  it.each([
    {
      kind: 'forbidden' as const,
      status: 403,
      pattern: 'app-forbidden-pattern',
      title: 'Not authorized',
    },
    {
      kind: 'not_found' as const,
      status: 404,
      pattern: 'app-not-found-pattern',
      title: 'Not found',
    },
  ])('shows the fixed $title panel for $status', async ({ kind, status, pattern, title }) => {
    const { root } = await render(refused(kind, status, kind));
    expect(root.querySelector(`${pattern} h2`)?.textContent?.trim()).toBe(title);
    expect(root.querySelector('app-error-pattern')).toBeNull();
    expect(root.textContent).not.toContain('Something went wrong');
    expect(root.textContent).not.toContain('Server message.');
  });

  it('states the wait for 429 and offers Retry only once it is over', async () => {
    const { fixture, root } = await render(refused('rate_limited', 429, 'rate_limited'));
    const notice = root.querySelector('app-retry-after')!;
    expect(notice.querySelector('h2')?.textContent?.trim()).toBe('429 · Rate limited');
    expect(notice.textContent).toContain('Retry after: 30 s');
    expect(notice.textContent).toContain('request-first');
    const button = notice.querySelector('button')!;
    expect(button.disabled).toBe(true);
    expect(button.textContent?.trim()).toBe('Retry available after the wait');
    expect(root.querySelector('app-error-pattern')).toBeNull();

    let retries = 0;
    fixture.componentInstance.retry.subscribe(() => (retries += 1));
    fixture.componentRef.setInput('retryEligible', true);
    await fixture.whenStable();
    button.click();
    expect(retries).toBe(1);
  });
});
