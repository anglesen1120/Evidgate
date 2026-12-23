import { describe, expect, it } from 'vitest';

import { maskTitle, readStep, type Reading } from './stepRules.js';
import type { CaseStep } from './types.js';

function read(action: string, expected = ''): Reading {
  const step: CaseStep = { no: 1, action, expected };
  return readStep(step);
}

const UNREADABLE: Reading = { kind: 'unreadable' };

describe('readStep actions', () => {
  it.each([
    ['Click the Save button', { kind: 'click', target: { name: 'Save', kind: 'button' } }],
    ['Click "Save"', { kind: 'click', target: { name: 'Save', kind: null } }],
    ['Tap the "Cancel" link', { kind: 'click', target: { name: 'Cancel', kind: 'link' } }],
    ['Nhấn vào nút "Lưu"', { kind: 'click', target: { name: 'Lưu', kind: 'button' } }],
    ['Chọn nút "Đăng nhập"', { kind: 'click', target: { name: 'Đăng nhập', kind: 'button' } }],
    [
      'Nhấp vào liên kết "Trang chủ"',
      { kind: 'click', target: { name: 'Trang chủ', kind: 'link' } },
    ],
    ['Open /settings/profile', { kind: 'goto', path: '/settings/profile' }],
    ['Go to the home page', { kind: 'goto', path: '' }],
    ['Mở trang chủ', { kind: 'goto', path: '' }],
    ['Truy cập /orders', { kind: 'goto', path: '/orders' }],
    ['Open "Settings"', { kind: 'click', target: { name: 'Settings', kind: null } }],
    [
      'Type "alice" into the Email field',
      { kind: 'fill', target: { name: 'Email', kind: 'field' }, value: 'alice' },
    ],
    [
      'Fill the Email field with "alice"',
      { kind: 'fill', target: { name: 'Email', kind: 'field' }, value: 'alice' },
    ],
    [
      'Nhập "alice" vào ô "Email"',
      { kind: 'fill', target: { name: 'Email', kind: 'field' }, value: 'alice' },
    ],
    [
      'Điền "alice" vào trường "Email"',
      { kind: 'fill', target: { name: 'Email', kind: 'field' }, value: 'alice' },
    ],
    [
      'Fill "Email" with "alice"',
      { kind: 'fill', target: { name: 'Email', kind: null }, value: 'alice' },
    ],
    ['Check the Terms checkbox', { kind: 'check', target: { name: 'Terms', kind: 'checkbox' } }],
    ['Tick "Newsletter"', { kind: 'check', target: { name: 'Newsletter', kind: null } }],
    ['Đánh dấu hộp kiểm "Đồng ý"', { kind: 'check', target: { name: 'Đồng ý', kind: 'checkbox' } }],
    ['Uncheck "Newsletter"', { kind: 'uncheck', target: { name: 'Newsletter', kind: null } }],
    ['Bỏ chọn "Đồng ý"', { kind: 'uncheck', target: { name: 'Đồng ý', kind: null } }],
    [
      'Select "Vietnam" from the Country dropdown',
      { kind: 'select', target: { name: 'Country', kind: 'combobox' }, value: 'Vietnam' },
    ],
    [
      'Chọn "Việt Nam" trong danh sách "Quốc gia"',
      { kind: 'select', target: { name: 'Quốc gia', kind: 'combobox' }, value: 'Việt Nam' },
    ],
    ['Hover over "Settings"', { kind: 'hover', target: { name: 'Settings', kind: null } }],
    ['Di chuột qua nút "Cài đặt"', { kind: 'hover', target: { name: 'Cài đặt', kind: 'button' } }],
  ] as const)('reads %j', (action, expectedAction) => {
    expect(read(action)).toEqual({ kind: 'readable', action: expectedAction, assertion: null });
  });

  it.each([
    'Do not click the Delete button',
    'Click the Save button if disabled',
    'Click the disabled Save button',
    'Click "Save" and click "Next"',
    'Click the button then wait',
    'Click Save and close',
    'Không nhấp vào nút "Xóa"',
    'Click on the field "Email"',
    'Open http://evil.test/x',
    'Open //evil.test/x',
    'Open /a\\b',
    'Open /a/../b',
    'Click the "A" button "B"',
    'Click ""',
    'Click the button',
    'Click `x`; rm -rf /',
    'Click "Save"\n"Next"',
    'Đánh dấu nút "Lưu"',
    'Nhập "alice" vào nút "Lưu"',
    'Chọn nút "Lưu" và bấm "Tiếp"',
    `Click "${'a'.repeat(1200)}"`,
  ])('refuses %j', (action) => {
    expect(read(action)).toEqual(UNREADABLE);
  });
});

describe('readStep expected assertions', () => {
  const click = 'Click the Search button';

  it.each([
    ['The Welcome message is visible', { kind: 'visible', name: 'Welcome message', roles: [] }],
    ['The "Saved" heading is visible', { kind: 'visible', name: 'Saved', roles: ['heading'] }],
    ['The "Saved" message is visible', { kind: 'visible', name: 'Saved', roles: [] }],
    ['Thông báo "Đã lưu" hiển thị', { kind: 'visible', name: 'Đã lưu', roles: [] }],
    ['The error message is not visible', { kind: 'absent', name: 'error message' }],
    ['"Error" does not appear', { kind: 'absent', name: 'Error' }],
    ['Trang không hiển thị "Lỗi"', { kind: 'absent', name: 'Lỗi' }],
    ['The URL is /dashboard', { kind: 'urlPath', path: '/dashboard' }],
    ['URL should be /settings?tab=2', { kind: 'urlPath', path: '/settings?tab=2' }],
    ['The page navigates to /dashboard', { kind: 'urlPath', path: '/dashboard' }],
    ['Chuyển đến /dashboard', { kind: 'urlPath', path: '/dashboard' }],
    [
      'The Email field has value "alice"',
      { kind: 'fieldValue', name: 'Email', roles: ['textbox', 'searchbox'], value: 'alice' },
    ],
    [
      'Ô Email có giá trị "alice"',
      { kind: 'fieldValue', name: 'Email', roles: ['textbox', 'searchbox'], value: 'alice' },
    ],
    [
      'The Email field is empty',
      { kind: 'fieldValue', name: 'Email', roles: ['textbox', 'searchbox'], value: '' },
    ],
  ] as const)('reads %j', (expected, expectedAssertion) => {
    expect(read(click, expected)).toEqual({
      kind: 'readable',
      action: { kind: 'click', target: { name: 'Search', kind: 'button' } },
      assertion: expectedAssertion,
    });
  });

  it.each([
    'The page works',
    'The user is logged in',
    'The URL is http://evil.test/x',
    'The URL is //evil.test',
    'The "Error" is visible and the "Warning" is visible',
    'nothing',
    `The message is ${'x'.repeat(1200)} visible`,
  ])('turns a non-empty unreadable expected %j into an unreadable step', (expected) => {
    expect(read(click, expected)).toEqual(UNREADABLE);
  });
});

describe('maskTitle', () => {
  it('masks a quoted secret-shaped value and listed secrets only', () => {
    const secret = 'a'.repeat(32);
    expect(maskTitle(`Type "${secret}" into the Token field`)).toBe(
      'Type "[redacted]" into the Token field',
    );
    expect(maskTitle('Type "hunter2" into the Password field', ['hunter2'])).toBe(
      'Type "[redacted]" into the Password field',
    );
    expect(maskTitle('Click the "Save" button')).toBe('Click the "Save" button');
  });
});
