import { ComponentHarness } from '@angular/cdk/testing';
import type { AuthoringVersionDetailDto, ManualCaseDetailDto } from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';

import type { AuthoringVersionsQuery } from '../../../core/data/authoring-editor-data.service';

export const CASE_ID = 'a4430000-0000-4000-8000-000000000001';
export function version(no: number): AuthoringVersionDetailDto {
  return {
    version_id: 'version-' + no,
    entity_kind: 'manual_test_case',
    entity_id: CASE_ID,
    version_no: no,
    batch_id: 'batch-' + no,
    change_kind: no === 1 ? 'create' : 'update',
    source: 'manual',
    content_hash: 'sha256:' + String(no).repeat(64),
    author: null,
    reason: 'Reason ' + no,
    ai_run_id: null,
    created_at: '2026-11-' + (10 + no) + 'T00:00:00Z',
    content: {
      title: 'Title ' + no,
      steps: [{ no: 1, action: 'Action ' + no, expected: 'Expected ' + no }],
    },
  };
}
export interface TimelineData {
  readCase: Mock;
  updateCase: Mock;
  versions: Mock;
  version: Mock;
  restoreVersion: Mock;
}

/** Two newest versions on page one, the oldest behind the cursor; a restore appends version 4. */
export function timelineData(
  versions: readonly AuthoringVersionDetailDto[],
  state: { appended: boolean },
): TimelineData {
  return {
    readCase: vi.fn().mockResolvedValue({
      view: {
        case_id: CASE_ID,
        version: 3,
        title: 'Case',
        description: null,
        precondition: null,
        priority: 'high',
        steps: [{ no: 1, action: 'A', expected: 'B' }],
        state: 'draft',
        code: 'AUTH-001',
        checklist_item_id: 'item',
        node_id: 'node',
        created_at: versions[0]?.created_at,
        updated_at: versions[0]?.created_at,
      } as ManualCaseDetailDto,
      etag: '"3"',
    }),
    updateCase: vi.fn(),
    versions: vi
      .fn()
      .mockImplementation((_project: string, _caseId: string, query: AuthoringVersionsQuery) =>
        Promise.resolve({
          items: query.cursor
            ? [versions[2]]
            : state.appended
              ? [version(4), ...versions.slice(0, 2)]
              : versions.slice(0, 2),
          next_cursor: query.cursor ? null : 'opaque-older',
        }),
      ),
    version: vi.fn().mockImplementation((_project: string, id: string) => {
      const view = versions.find((entry) => entry.version_id === id) ?? version(4);
      return Promise.resolve({ view, etag: '"' + view.content_hash + '"' });
    }),
    restoreVersion: vi.fn().mockImplementation(() => {
      state.appended = true;
      return Promise.resolve({ version: 4 });
    }),
  };
}
export class TimelineHarness extends ComponentHarness {
  static hostSelector = 'app-editor-timeline';
  readonly action = (name: string) => this.locatorFor(`button[aria-label="${name}"]`)();
  readonly actionIcon = (name: string) =>
    this.locatorFor(`button[aria-label="${name}"] hlm-icon`)();
  async click(selector: string) {
    await (await this.locatorFor(selector)()).click();
  }
  async ids() {
    return Promise.all(
      (await this.locatorForAll('[data-row-id]')()).map((row) => row.getAttribute('data-row-id')),
    );
  }
  async text() {
    return (await this.host()).text();
  }
  async disabled(selector: string) {
    const control = await this.locatorFor(selector)();
    return (
      (await control.getProperty<boolean>('disabled')) ||
      (await control.getAttribute('aria-disabled')) === 'true'
    );
  }
  async rowText() {
    return Promise.all((await this.locatorForAll('[data-row-id]')()).map((row) => row.text()));
  }
  async filter(value: string) {
    const input = await this.locatorFor('#case-history-filter')();
    await input.setInputValue(value);
    await input.dispatchEvent('input');
  }
  async count(selector: string) {
    return (await this.locatorForAll(selector)()).length;
  }
}
export class RestoreHarness extends ComponentHarness {
  static hostSelector = '[role="dialog"], [role="alertdialog"]';
  /** Confirms with a reason, typing one unless the dialog already holds some text. */
  async confirm() {
    if ((await this.reason()) === '') await this.fillReason('Restore the earlier steps');
    await this.submit();
  }
  async submit() {
    await (await this.locatorFor('[data-restore-confirm]')()).click();
  }
  async reason() {
    return (await this.locatorFor('#case-restore-reason')()).getProperty<string>('value');
  }
  async fillReason(value: string) {
    const field = await this.locatorFor('#case-restore-reason')();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
  }
  async invalid() {
    return (await this.locatorFor('#case-restore-reason')()).getAttribute('aria-invalid');
  }
  async cancel() {
    await (await this.locatorFor('[data-restore-cancel]')()).click();
  }
  async busy() {
    return (await this.locatorFor('[aria-busy]')()).getAttribute('aria-busy');
  }
  async errorPanels() {
    return (await this.locatorForAll('app-request-state')()).length;
  }
  async text() {
    return (await this.host()).text();
  }
}
