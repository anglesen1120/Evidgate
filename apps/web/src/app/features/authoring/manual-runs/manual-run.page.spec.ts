import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { vi } from 'vitest';

import { ManualRunCaseViewComponent } from './manual-run-case-view.component';
import { caseViewOf } from './manual-run.model';
import { SHORTCUT_STORAGE_KEY } from './manual-run-shortcuts';
import {
  ALL,
  chooseRelease,
  detail,
  HOSTILE,
  liveText,
  open,
  press,
  query,
  RELEASE_ID,
  row,
  saved,
  settle,
} from './manual-run.page.test-support';
import { apiRequestError } from './manual-run.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

describe('ManualRunPage', () => {
  provideLayoutTestStubs();
  beforeEach(() => localStorage.removeItem(SHORTCUT_STORAGE_KEY));
  afterEach(() => {
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it('shows markup in case text as text and isolates direction controls', async () => {
    const { root } = await open();

    const title = query(root, 'app-manual-run-case-view h2 bdi');
    expect(title.textContent).toBe(HOSTILE);
    expect(root.querySelector('img')).toBeNull();
    const runName = query(root, 'h1');
    expect(runName.textContent).toContain('Sprint');
    expect(runName.textContent).not.toContain('\u202E');
  });

  it('says a step has no expected result instead of leaving its heading empty', async () => {
    const fixture = TestBed.createComponent(ManualRunCaseViewComponent);
    const steps = [
      { no: 1, action: 'Open', expected: '  ' },
      { no: 2, action: 'Submit', expected: 'The overview opens' },
    ];
    fixture.componentRef.setInput(
      'view',
      caseViewOf({ ...row(2), content: { title: 'Sign in', steps: { steps } } }),
    );
    fixture.componentRef.setInput('position', 2);
    fixture.componentRef.setInput('total', 3);
    await fixture.whenStable();

    const root = fixture.nativeElement as HTMLElement;
    const expected = [...root.querySelectorAll('dl > div:last-child dd')];
    expect(expected.map((value) => value.textContent?.trim())).toEqual([
      'No expected result yet',
      'The overview opens',
    ]);
  });

  it('says nothing about filing to a member who may not file', async () => {
    const { root, trackers } = await open(ALL, 'open', saved('failed'));

    expect(root.querySelector('app-manual-result-filing')).toBeNull();
    expect(root.textContent).not.toContain('bug');
    expect(trackers.listConnections).not.toHaveBeenCalled();
  });

  it('reads the connections for a failed result only', async () => {
    const { data, root, trackers } = await open([...ALL, 'tracker:create_issue']);
    expect(trackers.listConnections).not.toHaveBeenCalled();
    data.record.mockResolvedValue(saved('failed'));

    press('f');
    await settle();

    expect(trackers.listConnections).toHaveBeenCalledTimes(1);
    expect(root.querySelector('[data-filing-no-connection]')).not.toBeNull();
  });

  it('records from the keyboard and says what was saved', async () => {
    const { data, root } = await open();
    data.record.mockResolvedValue(saved('passed'));

    press('p');
    await settle();

    expect(data.record).toHaveBeenCalledTimes(1);
    expect(liveText(root)).toContain('Passed');
    expect(query(root, 'app-manual-run-latest-result').textContent).toContain('Passed');
  });

  it('ignores single keys while typing a note', async () => {
    const { data, root } = await open();

    press('p', query(root, 'textarea'));
    press('j', query(root, 'textarea'));
    await settle();

    expect(data.record).not.toHaveBeenCalled();
    expect(query(root, 'app-manual-run-case-view h2').textContent).toContain('<img');
  });

  it.each([
    ['an open run', ALL, 'open'],
    ['a reader', ['authoring:read'], 'open'],
    ['a closed run', ALL, 'closed'],
  ] as const)('lands on the page title when entering as %s', async (_case, permissions, state) => {
    const { root } = await open(permissions, state);

    expect(document.activeElement).toBe(query(root, 'h1'));
  });

  it('shows another project’s run as not found and reads nothing more', async () => {
    const { data, releases, root } = await open(ALL, 'open', null, 'p2');

    expect(root.querySelector('app-manual-run-header')).toBeNull();
    expect(root.querySelector('app-not-found-pattern')).not.toBeNull();
    expect(root.textContent).not.toContain('Sprint');
    expect(data.get).toHaveBeenCalledTimes(1);
    expect(releases.get).not.toHaveBeenCalled();
    expect(data.summary).not.toHaveBeenCalled();
  });

  it('moves focus to the closed notice when a bind finds the run closed', async () => {
    const { data, root } = await open([...ALL, 'run:read'], 'open', null, 'p1', true);
    data.bind.mockRejectedValue(
      apiRequestError({ kind: 'conflict', status: 409, code: 'manual_run_closed' }),
    );
    data.get.mockResolvedValue(detail('closed'));
    query<HTMLButtonElement>(root, '[data-change-release]').click();
    await settle();
    await chooseRelease('Storefront 12');

    query<HTMLButtonElement>(document, '[data-bind-confirm]').click();
    await vi.waitFor(() => expect(document.querySelector('[data-bind-dialog]')).toBeNull());
    await settle();

    expect(data.bind).toHaveBeenCalledWith('r1', RELEASE_ID, expect.anything(), expect.anything());
    expect(document.activeElement).toBe(query(root, '[data-closed-by-other]'));
  });

  it.each([
    ['unreachable', apiRequestError({ kind: 'network', status: 0 }), 'app-error-pattern'],
    [
      'rate limited',
      apiRequestError({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 }),
      'app-retry-after',
    ],
  ])('says a first summary read that is %s failed, not a refresh', async (_case, error, panel) => {
    const { data, root } = await open();
    data.summary.mockRejectedValue(error);

    await TestBed.inject(Router).navigateByUrl('/manual-runs/r1?view=summary');
    await settle();

    const summary = query(root, 'app-manual-run-summary');
    expect(summary.querySelector(panel)).not.toBeNull();
    expect(summary.textContent).not.toContain('Could not refresh');
  });

  it('moves focus to the case heading on J and to the note on N', async () => {
    const { root } = await open();

    press('j');
    await settle();

    const heading = query(root, 'app-manual-run-case-view h2');
    expect(heading.textContent).toContain('Case 2');
    expect(document.activeElement).toBe(heading);

    press('n');
    await settle();
    expect(document.activeElement?.tagName).toBe('TEXTAREA');
  });

  it('focuses Retry after an unconfirmed send, then the pressed button once saved', async () => {
    const { data, root } = await open();
    data.record.mockRejectedValueOnce(apiRequestError({ kind: 'network', status: 0 }));

    press('f');
    await settle();

    const retry = document.activeElement;
    expect(retry?.textContent).toContain('Retry');
    press('p');
    expect(data.record).toHaveBeenCalledTimes(1);

    data.record.mockResolvedValueOnce(saved('failed'));
    (retry as HTMLButtonElement).click();
    await settle();

    // Same body and idempotency key; only the abort signal differs.
    expect(data.record.mock.calls[1]?.slice(0, 3)).toEqual(data.record.mock.calls[0]?.slice(0, 3));
    expect(document.activeElement).toBe(query(root, '[data-result="failed"]'));
  });

  it('keeps the unsent note on screen and focuses the notice when someone else closed the run', async () => {
    const { data, page, root } = await open();
    data.record.mockRejectedValue(
      apiRequestError({ kind: 'conflict', status: 409, code: 'manual_run_closed' }),
    );
    const note = query<HTMLTextAreaElement>(root, 'textarea');
    note.value = 'Checkout froze';
    note.dispatchEvent(new Event('input'));
    data.get.mockResolvedValue(detail('closed'));

    query<HTMLButtonElement>(root, '[data-result="failed"]').click();
    await settle();

    const notice = query(root, '[data-closed-by-other]');
    expect(document.activeElement).toBe(notice);
    expect(notice.textContent).toContain('Your result was not saved.');
    expect(notice.textContent).toContain('Checkout froze');
    expect(root.querySelector('[data-result]')).toBeNull();
    expect(root.querySelector('textarea')).toBeNull();
    expect(page.hasUnsentWork()).toBe(true);
  });

  it('gives a reader no write control and lets no key write', async () => {
    const { data, root } = await open(['authoring:read']);

    press('p');
    await settle();

    expect(data.record).not.toHaveBeenCalled();
    expect(root.querySelector('[data-result]')).toBeNull();
    expect(root.querySelector('textarea, input[type="file"]')).toBeNull();
    expect(root.textContent).not.toContain('Close run');
    expect(root.querySelector('[data-next]')).not.toBeNull();
  });

  it('shows the receipt and no write control for a closed run', async () => {
    const { data, root } = await open(ALL, 'closed');

    press('p');
    await settle();

    expect(data.record).not.toHaveBeenCalled();
    expect(root.querySelector('app-manual-run-receipt')).not.toBeNull();
    expect(root.querySelector('[data-result]')).toBeNull();
    expect(root.querySelector('textarea')).toBeNull();
  });

  it('keeps the release after a refused bind and returns focus to its button', async () => {
    const { data, root } = await open([...ALL, 'run:read'], 'open', null, 'p1', true);
    data.bind.mockRejectedValue(
      apiRequestError({ kind: 'validation', status: 422, code: 'release_not_active' }),
    );
    query<HTMLButtonElement>(root, '[data-change-release]').click();
    await settle();

    const field = query<HTMLButtonElement>(document, '#manual-run-bind-release');
    expect(document.activeElement).toBe(field);
    await chooseRelease('Storefront 12');
    query<HTMLButtonElement>(document, '[data-bind-confirm]').click();
    await settle();

    expect(query(document, '[data-bind-dialog]').textContent).toContain(
      'This release is not active. Nothing changed.',
    );
    expect(field.textContent).toContain('Storefront 12');
    expect(query(document, '[data-bind-dialog]').textContent).not.toContain(RELEASE_ID);

    query<HTMLButtonElement>(document, '[data-bind-cancel]').click();
    await settle();
    expect(document.activeElement).toBe(query(root, '[data-change-release]'));
  });

  it('closes the open release list on Escape before the dialog', async () => {
    const { root } = await open([...ALL, 'run:read'], 'open', null, 'p1', true);
    query<HTMLButtonElement>(root, '[data-change-release]').click();
    await settle();
    const field = query<HTMLButtonElement>(document, '#manual-run-bind-release');
    const press = async (key: string) => {
      field.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
      await settle();
    };

    await press('Enter');
    expect(field.getAttribute('aria-expanded')).toBe('true');
    await press('Escape');
    expect(field.getAttribute('aria-expanded')).toBe('false');
    expect(document.querySelector('[data-bind-dialog]')).not.toBeNull();

    await press('Escape');
    await vi.waitFor(() => expect(document.querySelector('[data-bind-dialog]')).toBeNull());
  });

  it.each([
    ['releases are closed', [...ALL, 'run:read'], false],
    ['the role cannot read runs', ALL, true],
  ])('offers no release change where %s', async (_case, permissions, releasesOpen) => {
    const { root, releases } = await open(permissions, 'open', null, 'p1', releasesOpen);

    expect(root.querySelector('app-manual-run-header')).not.toBeNull();
    expect(root.querySelector('[data-change-release]')).toBeNull();
    expect(releases.list).not.toHaveBeenCalled();
  });

  it('asks before leaving with an unsent note, but not for a query change', async () => {
    const { root } = await open();
    const note = query<HTMLTextAreaElement>(root, 'textarea');
    note.value = 'half typed';
    note.dispatchEvent(new Event('input'));
    const router = TestBed.inject(Router);

    await router.navigateByUrl('/manual-runs/r1?case=2');
    expect(document.querySelector('[data-leave-stay]')).toBeNull();

    const leaving = router.navigateByUrl('/elsewhere');
    await vi.waitFor(() => expect(document.querySelector('[data-leave-stay]')).not.toBeNull());
    query<HTMLButtonElement>(document, '[data-leave-stay]').click();
    expect(await leaving).toBe(false);
    expect(router.url).toBe('/manual-runs/r1?case=2');
  });

  it('offers a download only to a role that may read artifacts', async () => {
    const latest = saved('failed');
    latest.files = [
      {
        artifact_id: 'a1',
        kind: 'screenshot',
        bytes: 2048,
        state: 'ready',
        scan_state: 'clean',
        file_name: 'shot\u202Egnp.exe',
      },
    ];
    const { data, root } = await open(['authoring:read'], 'open', latest);
    // Without `case=` the page opens the first case that has no result yet.
    expect(root.querySelector('[data-linked-file]')).toBeNull();
    await TestBed.inject(Router).navigateByUrl('/manual-runs/r1?case=1');
    await settle();
    const file = query(root, '[data-linked-file]');

    expect(file.getAttribute('data-linked-state')).toBe('available');
    expect(file.textContent).not.toContain('\u202E');
    expect(root.querySelector('[data-download]')).toBeNull();
    expect(data.getArtifactDownloadUrl).not.toHaveBeenCalled();
  });

  it('opens a signed download in a new tab and says it was started', async () => {
    const latest = saved('failed');
    latest.files = [
      {
        artifact_id: 'a1',
        kind: 'screenshot',
        bytes: 2048,
        state: 'ready',
        scan_state: 'clean',
        file_name: 'shot.png',
      },
    ];
    const { data, root } = await open(ALL, 'open', latest);
    await TestBed.inject(Router).navigateByUrl('/manual-runs/r1?case=1');
    await settle();
    data.getArtifactDownloadUrl.mockResolvedValue({ download_url: 'https://files.test/shot' });
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => undefined);
    try {
      query<HTMLButtonElement>(root, '[data-download]').click();
      await settle();
      expect(data.getArtifactDownloadUrl).toHaveBeenCalledWith('a1', expect.any(AbortSignal));
      expect(root.querySelector('[data-download-started]')?.textContent).toContain(
        'The download was started in a new tab.',
      );
      expect(liveText(root)).toContain('The download was started in a new tab.');
    } finally {
      click.mockRestore();
    }
  });

  it('keeps single keys off the case list on a phone', async () => {
    vi.stubGlobal('matchMedia', () => ({ matches: true }));
    const { data, root } = await open();

    press('p');
    await settle();
    expect(data.record).not.toHaveBeenCalled();

    query<HTMLButtonElement>(root, '[data-row="2"]').click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/manual-runs/r1?case=2');
    expect(document.activeElement).toBe(query(root, 'app-manual-run-case-view h2'));

    query<HTMLButtonElement>(root, '[data-back]').click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/manual-runs/r1');
    expect(document.activeElement).toBe(query(root, '[data-row="2"]'));
    vi.unstubAllGlobals();
  });

  it('closes only after fresh counts, then moves focus to the receipt', async () => {
    const { data, root } = await open();
    data.summary.mockResolvedValue({ counts: detail().counts });
    data.close.mockResolvedValue({ run_id: 'r1' });
    const trigger = [...root.querySelectorAll('button')].find((button) =>
      button.textContent.includes('Close run'),
    );
    expect(trigger).toBeDefined();
    data.get.mockResolvedValue(detail('closed'));

    trigger?.click();
    await settle();

    expect(document.activeElement).toBe(query(document, '[data-close-cancel]'));
    press('p', query(document, '[data-close-cancel]'));
    expect(data.record).not.toHaveBeenCalled();

    query<HTMLButtonElement>(document, '[data-close-confirm]').click();
    await settle();

    expect(data.close).toHaveBeenCalledTimes(1);
    expect(document.activeElement?.closest('app-manual-run-receipt')).not.toBeNull();
  });
});
