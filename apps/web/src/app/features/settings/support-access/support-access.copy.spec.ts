import { clearTranslations, loadTranslations } from '@angular/localize';
import { readFileSync } from 'node:fs';
import { scopeText } from './support-access.copy';

/** The Vietnamese targets of the scope sentences, keyed by message id. */
function vietnameseScopes(): Record<string, string> {
  const catalog = new DOMParser().parseFromString(
    readFileSync('src/locale/messages.vi.xlf', 'utf8'),
    'application/xml',
  );
  return Object.fromEntries(
    [...catalog.querySelectorAll('trans-unit[id^="settings.support.scope."]')].map((unit) => [
      unit.getAttribute('id') ?? '',
      unit.querySelector('target')?.textContent ?? '',
    ]),
  );
}

describe('scopeText in Vietnamese', () => {
  beforeAll(() => loadTranslations(vietnameseScopes()));
  afterAll(() => clearTranslations());

  it.each([
    ['project:read', true, 'có thể đọc các dự án được nêu tên'],
    ['project:read', false, 'dữ liệu dự án vẫn đóng'],
    ['billing:write', true, 'có thể thay đổi gói của tổ chức'],
    ['usage:read', false, 'tổng mức sử dụng của tổ chức'],
    ['diagnostics:attach', true, 'Đừng phê duyệt'],
  ] as const)('translates %s (names projects: %s)', (scope, namesProjects, expected) => {
    expect(scopeText(scope, namesProjects).text).toContain(expected);
  });
});
