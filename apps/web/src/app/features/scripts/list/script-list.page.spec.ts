import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import type { GeneratedScriptListResponse } from '@evidgate/sdk';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SCRIPT_LIST_COPY } from '../view/script-copy';
import { REVISION_BADGES, STATE_BADGES } from '../view/script-labels';
import {
  CASE_ID,
  OTHER_SCRIPT_ID,
  SCRIPT_ID,
  SCRIPT_URL,
  dialog,
  listItem,
  mountScripts,
  pressEscape,
  refusal,
  scriptDetail,
  scriptsData,
  settle,
  sourceOf,
  type ScriptsData,
} from '../view/script-view.testing';

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((yes) => {
    resolve = yes;
  });
  return { promise, resolve };
}

function queryParam(name: string): string | null {
  return new URL(TestBed.inject(Router).url, 'http://list').searchParams.get(name);
}

describe('ScriptListPage', () => {
  provideLayoutTestStubs();
  let data: ScriptsData;

  beforeEach(() => {
    data = scriptsData();
    data.list.mockResolvedValue({ items: [listItem(SCRIPT_ID)], next_cursor: null });
    data.read.mockResolvedValue({ script: scriptDetail(SCRIPT_ID), etag: '"4"' });
    data.content.mockResolvedValue(sourceOf(SCRIPT_ID, 'test'));
  });

  afterEach(() => {
    history.replaceState(null, '');
  });

  function element<T extends HTMLElement = HTMLElement>(selector: string): T | null {
    return document.querySelector<T>(selector);
  }

  it('shows the loading state until the first page arrives', async () => {
    const pending = deferred<GeneratedScriptListResponse>();
    data.list.mockReturnValue(pending.promise);
    const router = await mountScripts(data, ['authoring:read']);
    expect(element('app-loading-pattern')).not.toBeNull();
    expect(element('[data-row-id]')).toBeNull();
    expect(document.body.textContent).not.toContain(SCRIPT_LIST_COPY.emptyTitle);

    pending.resolve({ items: [listItem(SCRIPT_ID)], next_cursor: null });
    await settle(router);
    expect(element(`[data-row-id="${SCRIPT_ID}"]`)).not.toBeNull();
  });

  it('says the project has no generated scripts when nothing is filtered', async () => {
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    await mountScripts(data, ['authoring:read']);
    expect(element('[data-row-id]')).toBeNull();
    expect(document.body.textContent).toContain(SCRIPT_LIST_COPY.emptyTitle);
    expect(document.body.textContent).not.toContain(SCRIPT_LIST_COPY.noMatchTitle);
  });

  it('says the filters match nothing and clears them back to the full list', async () => {
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    const router = await mountScripts(data, ['authoring:read'], `${SCRIPT_URL}?state=flaky`);
    expect(document.body.textContent).toContain(SCRIPT_LIST_COPY.noMatchTitle);
    expect(document.body.textContent).not.toContain(SCRIPT_LIST_COPY.emptyTitle);

    data.list.mockClear();
    data.list.mockResolvedValue({ items: [listItem(SCRIPT_ID)], next_cursor: null });
    const clear = [...document.querySelectorAll<HTMLButtonElement>('button')].find(
      (button) => button.textContent?.includes(SCRIPT_LIST_COPY.clearFilters) === true,
    );
    clear?.click();
    await settle(router);
    expect(data.list).toHaveBeenLastCalledWith('p-1', { limit: 20 }, expect.anything());
    expect(queryParam('state')).toBeNull();
    expect(element(`[data-row-id="${SCRIPT_ID}"]`)).not.toBeNull();
  });

  it('names authoring:read when the list read is forbidden', async () => {
    data.list.mockRejectedValue(refusal('forbidden', 403));
    await mountScripts(data, ['authoring:read']);
    const panel = element('[data-scripts-forbidden]');
    expect(panel?.textContent).toContain('authoring:read');
    expect(document.body.textContent).not.toContain(SCRIPT_LIST_COPY.emptyTitle);
  });

  it('shows the message of a 401 rather than the forbidden panel', async () => {
    data.list.mockRejectedValue(
      refusal('unauthenticated', 401, {
        message: 'Session expired on the server.',
        requestId: 'req-401',
      }),
    );
    await mountScripts(data, ['authoring:read']);
    expect(document.body.textContent).toContain('Session expired on the server.');
    expect(document.body.textContent).toContain('req-401');
    expect(element('[data-scripts-forbidden]')).toBeNull();
  });

  it('shows a 429 with its wait and request id', async () => {
    data.list.mockRejectedValue(
      refusal('rate_limited', 429, { retryAfterSeconds: 30, requestId: 'req-429' }),
    );
    await mountScripts(data, ['authoring:read']);
    expect(document.body.textContent).toContain('429');
    expect(document.body.textContent).toContain('req-429');
  });

  it('shows a 503 with its wait and request id', async () => {
    data.list.mockRejectedValue(
      refusal('unavailable', 503, { retryAfterSeconds: 60, requestId: 'req-503' }),
    );
    await mountScripts(data, ['authoring:read']);
    expect(document.body.textContent).toContain('503');
    expect(document.body.textContent).toContain('req-503');
  });

  it('shows a repeated page marker as a failure and does not follow it', async () => {
    data.list.mockResolvedValueOnce({ items: [listItem(SCRIPT_ID)], next_cursor: 'c-1' });
    data.list.mockResolvedValueOnce({ items: [listItem(OTHER_SCRIPT_ID)], next_cursor: 'c-1' });
    const router = await mountScripts(data, ['authoring:read']);
    const next = document.querySelector<HTMLButtonElement>('button[data-page="next"]');
    expect(next).not.toBeNull();
    next?.click();
    await settle(router);

    expect(element('[data-script-repeated-cursor]')?.textContent).toContain(
      SCRIPT_LIST_COPY.repeatedTitle,
    );
    expect(element(`[data-row-id="${OTHER_SCRIPT_ID}"]`)).not.toBeNull();
    const after = document.querySelector<HTMLButtonElement>('button[data-page="next"]');
    expect(after?.getAttribute('aria-disabled')).toBe('true');
    data.list.mockClear();
    after?.click();
    await settle(router);
    expect(data.list).not.toHaveBeenCalled();
  });

  it('reads every filter from the URL and mirrors a filter change back to it', async () => {
    const router = await mountScripts(
      data,
      ['authoring:read'],
      `${SCRIPT_URL}?state=flaky&revision=approved&case=${CASE_ID}`,
    );
    expect(data.list).toHaveBeenCalledWith(
      'p-1',
      { limit: 20, state: 'flaky', revision_state: 'approved', case: CASE_ID },
      expect.anything(),
    );
    expect(element('app-script-filters')?.textContent).toContain(STATE_BADGES.flaky.label);
    expect(element('app-script-filters')?.textContent).toContain(REVISION_BADGES.approved.label);
    expect(element('[data-case-chip]')).not.toBeNull();

    data.list.mockClear();
    await router.navigateByUrl(`${SCRIPT_URL}?state=active`);
    await settle(router);
    expect(data.list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: 20, state: 'active' },
      expect.anything(),
    );
  });

  it('puts the only-this-case filter into the URL and reads page one for it', async () => {
    const router = await mountScripts(data, ['authoring:read']);
    expect(data.list).toHaveBeenCalledTimes(1);
    data.list.mockClear();
    const only = document.querySelector<HTMLButtonElement>('[data-only-case]');
    expect(only).not.toBeNull();
    only?.click();
    await settle(router);
    expect(queryParam('case')).toBe(CASE_ID);
    expect(data.list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: 20, case: CASE_ID },
      expect.anything(),
    );
  });

  it('opens the dialog from ?script= and returns focus to the row after Escape', async () => {
    const router = await mountScripts(
      data,
      ['authoring:read'],
      `${SCRIPT_URL}?script=${SCRIPT_ID}`,
    );
    expect(dialog()).not.toBeNull();
    expect(data.read).toHaveBeenCalledWith('p-1', SCRIPT_ID, expect.anything());
    expect(element<HTMLAnchorElement>(`[data-script-return="link:${SCRIPT_ID}"]`)).not.toBeNull();

    pressEscape();
    await settle(router);
    await settle(router);

    expect(dialog()).toBeNull();
    expect(queryParam('script')).toBeNull();
    expect(document.activeElement).toBe(element(`[data-script-return="link:${SCRIPT_ID}"]`));
  });

  it('renders no write control on the list without script:generate', async () => {
    const router = await mountScripts(
      data,
      ['authoring:read'],
      `${SCRIPT_URL}?script=${SCRIPT_ID}`,
    );
    expect(dialog()).not.toBeNull();
    expect(document.querySelector('[data-script-dialog] [data-action]')).toBeNull();
    pressEscape();
    await settle(router);
    expect(document.querySelector('[data-action]')).toBeNull();
  });
});
