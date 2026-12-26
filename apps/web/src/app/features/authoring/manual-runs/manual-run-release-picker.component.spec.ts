import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ReleasePage, ReleaseSummary } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ManualRunReleasePickerComponent } from './manual-run-release-picker.component';
import { apiRequestError, deferred, releaseSummary } from './manual-run.testing';

type Page = ReleasePage;

const page = (items: ReleaseSummary[], next_cursor: string | null = null): Page => ({
  items,
  next_cursor,
});

async function settle(): Promise<void> {
  const fixtureTurns = 4;
  for (let turn = 0; turn < fixtureTurns; turn += 1) {
    TestBed.tick();
    await new Promise((resolve) => setTimeout(resolve));
  }
}

async function render(list: ReturnType<typeof vi.fn>) {
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      { provide: ReleasesDataService, useValue: { list } },
    ],
  });
  const fixture = TestBed.createComponent(ManualRunReleasePickerComponent);
  fixture.componentRef.setInput('inputId', 'release');
  fixture.componentRef.setInput('label', 'Release');
  fixture.componentRef.setInput('projectId', 'p1');
  fixture.componentRef.setInput('value', '');
  fixture.componentRef.setInput('allowNone', true);
  const picked: string[] = [];
  fixture.componentInstance.picked.subscribe((id) => picked.push(id));
  const root = fixture.nativeElement as HTMLElement;
  document.body.append(root);
  await settle();
  const trigger = (): HTMLButtonElement => root.querySelector<HTMLButtonElement>('#release')!;
  const options = async (): Promise<HTMLElement[]> => {
    trigger().click();
    await settle();
    return [...document.querySelectorAll<HTMLElement>('[role="option"]')];
  };
  const words = (): string => (root.textContent ?? '').replace(/\s+/g, ' ');
  return { root, trigger, options, words, picked };
}

describe('ManualRunReleasePickerComponent', () => {
  provideLayoutTestStubs();

  afterEach(() => {
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it('offers active releases by name, says why drafts are missing, and emits the id', async () => {
    const view = await render(
      vi
        .fn()
        .mockResolvedValue(
          page([
            releaseSummary('rel-1', 'Storefront 12'),
            releaseSummary('rel-2', 'Storefront 13 draft', 'draft'),
          ]),
        ),
    );

    expect(view.words()).toContain('Only active releases can be attached. 1 draft release');
    const options = await view.options();
    expect(options.map((option) => option.textContent?.trim())).toEqual([
      'No release',
      'Storefront 12',
    ]);
    options[1]?.click();
    await settle();

    expect(view.picked).toEqual(['rel-1']);
    expect(view.words()).not.toContain('rel-1');
  });

  it('says there is no active release to attach', async () => {
    const view = await render(
      vi.fn().mockResolvedValue(page([releaseSummary('rel-2', 'Next', 'draft')])),
    );

    expect(view.words()).toContain('This project has no active release.');
    expect((await view.options()).map((option) => option.textContent?.trim())).toEqual([
      'No release',
    ]);
  });

  it('shows that it is loading, then the releases', async () => {
    const pending = deferred<Page>();
    const view = await render(vi.fn().mockReturnValue(pending.promise));

    expect(view.root.querySelector('app-loading-pattern')).not.toBeNull();
    expect(view.root.querySelector('[data-release-note]')).toBeNull();

    pending.resolve(page([releaseSummary('rel-1', 'Storefront 12')]));
    await settle();

    expect(view.root.querySelector('app-loading-pattern')).toBeNull();
    expect(view.root.querySelector('[data-release-note]')).not.toBeNull();
  });

  it.each([
    ['unreachable', { kind: 'network', status: 0 } as const, 'app-error-pattern'],
    [
      'rate limited',
      { kind: 'rate_limited', status: 429, retryAfterSeconds: 30 } as const,
      'app-retry-after',
    ],
    ['refused', { kind: 'forbidden', status: 403 } as const, 'app-forbidden-pattern'],
  ])('says a list that is %s could not be read', async (_case, error, panel) => {
    const view = await render(vi.fn().mockRejectedValue(apiRequestError(error)));

    expect(view.root.querySelector(panel)).not.toBeNull();
    expect(view.root.querySelector('[data-release-note]')).toBeNull();
  });

  it('keeps the first page when the next one fails, and reads it again on retry', async () => {
    const list = vi
      .fn()
      .mockResolvedValueOnce(page([releaseSummary('rel-1', 'Storefront 12')], 'c1'))
      .mockRejectedValueOnce(apiRequestError({ kind: 'network', status: 0, retryable: true }))
      .mockResolvedValueOnce(page([releaseSummary('rel-3', 'Storefront 11')]));
    const view = await render(list);

    view.root.querySelector<HTMLButtonElement>('[data-more-releases]')!.click();
    await settle();
    expect(view.root.querySelector('app-error-pattern')).not.toBeNull();

    const retry = [...view.root.querySelectorAll('button')].find((button) =>
      button.textContent?.includes('Retry'),
    );
    retry!.click();
    await settle();

    expect(list).toHaveBeenCalledTimes(3);
    expect(list).toHaveBeenLastCalledWith('p1', { limit: 100, cursor: 'c1' });
    expect((await view.options()).map((option) => option.textContent?.trim())).toEqual([
      'No release',
      'Storefront 12',
      'Storefront 11',
    ]);
  });
});
