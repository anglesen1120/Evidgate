import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { vi } from 'vitest';

import { SHORTCUT_STORAGE_KEY } from './manual-run-shortcuts';
import { ALL, detail, open, press, query, saved, settle } from './manual-run.page.test-support';

const arrive = () =>
  window.history.replaceState({ created: { caseCount: 3, retired: 0, notApproved: 0 } }, '');

const recorderOf = (root: ParentNode): string =>
  query(root, 'app-manual-run-recorder [data-recorder]').textContent.trim();

describe('ManualRunPage arrival and recorder', () => {
  beforeEach(() => localStorage.removeItem(SHORTCUT_STORAGE_KEY));
  afterEach(() => {
    window.history.replaceState(null, '');
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it('drops the run-created banner with the first recorded result', async () => {
    arrive();
    const { data, root } = await open();
    data.record.mockResolvedValue(saved('passed'));
    expect(root.querySelector('[data-created]')).not.toBeNull();

    press('p');
    await settle();

    expect(root.querySelector('[data-created]')).toBeNull();
  });

  it('drops the run-created banner when the run is closed', async () => {
    arrive();
    const { data, root } = await open();
    data.summary.mockResolvedValue({ counts: detail().counts });
    data.close.mockResolvedValue({ run_id: 'r1' });
    data.get.mockResolvedValue(detail('closed'));
    expect(root.querySelector('[data-created]')).not.toBeNull();
    [...root.querySelectorAll('button')]
      .find((button) => button.textContent.includes('Close run'))
      ?.click();
    await settle();

    query<HTMLButtonElement>(document, '[data-close-confirm]').click();
    await vi.waitFor(() => expect(data.close).toHaveBeenCalled());
    await settle();

    expect(root.querySelector('[data-created]')).toBeNull();
  });

  it('drops the run-created banner when dismissed and moves focus to the title', async () => {
    arrive();
    const { root } = await open();
    const dismiss = query<HTMLButtonElement>(root, '[data-created] button');
    dismiss.focus();

    dismiss.click();
    await settle();

    expect(root.querySelector('[data-created]')).toBeNull();
    expect(document.activeElement).toBe(query(root, 'h1'));
  });

  it('names the caller by their own name after they record', async () => {
    const view = await open();
    view.data.record.mockResolvedValue(saved('passed'));

    press('p');
    await settle();
    await TestBed.inject(Router).navigateByUrl('/manual-runs/r1?case=1');
    await settle();

    expect(recorderOf(view.root)).toBe('Ada Lovelace');
    expect(query(view.root, 'app-manual-run-recorder').textContent).not.toContain('user-1');
  });

  it.each([
    ['their e-mail to a member reader', [...ALL, 'membership:read'], 'grace@acme.test'],
    ['"Project member" without membership:read', ALL, 'Project member'],
  ])('names another recorder by %s and never prints the id', async (_case, permissions, name) => {
    const latest = { ...saved('passed'), executed_by: 'user-2' };
    const { root } = await open(permissions, 'open', latest);
    await TestBed.inject(Router).navigateByUrl('/manual-runs/r1?case=1');
    await settle();

    expect(recorderOf(root)).toBe(name);
    expect(query(root, 'app-manual-run-recorder').textContent).not.toContain('user-2');
  });
});
