import { describe, expect, it } from 'vitest';

import { isDestructive } from './destructive.js';

describe('isDestructive', () => {
  it.each([
    'Delete account',
    'Remove the last item',
    'Pay now',
    'Purchase the plan',
    'Buy credits',
    'Send the form',
    'Transfer funds',
    'Request a refund',
    'Submit order',
    'Xóa bản ghi',
    'xoá mục này',
    'Thanh toán',
    'Mua ngay',
    'Gửi biểu mẫu',
    'Chuyển tiền',
    'Hoàn tiền',
    'Huỷ bỏ',
    'hủy tài khoản',
    'xoa du lieu',
    'thanh toan don hang',
  ])('flags %j', (text) => {
    expect(isDestructive(text)).toBe(true);
  });

  it.each([
    'Save changes',
    'Search',
    'Open settings',
    'Lưu thay đổi',
    'Tìm kiếm',
    'undeleted draft',
    'message',
  ])('does not flag %j', (text) => {
    expect(isDestructive(text)).toBe(false);
  });

  it('flags when only the second text is destructive', () => {
    expect(isDestructive('Click the button', 'Delete')).toBe(true);
  });
});
