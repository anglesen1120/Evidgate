import { describe, expect, it } from 'vitest';
import {
  reportHeader,
  reportValue,
  type ReportHeaderKey,
  type ReportValueSet,
} from './report-column-labels';

const HEADERS: readonly (readonly [ReportHeaderKey, string, string])[] = [
  ['id', 'ID', 'Mã'],
  ['title', 'Title', 'Tiêu đề'],
  ['kind', 'Kind', 'Loại'],
  ['ref', 'Reference', 'Tham chiếu'],
  ['version_no', 'Version', 'Phiên bản'],
  ['current_version_no', 'Current version', 'Phiên bản hiện tại'],
  ['priority', 'Priority', 'Ưu tiên'],
  ['checklist_items', 'Checklist items', 'Mục checklist'],
  ['cases', 'Cases', 'Ca kiểm thử'],
  ['total_cases', 'Total cases', 'Tổng số ca kiểm thử'],
  ['status', 'Status', 'Trạng thái'],
  ['stale_cases', 'Stale cases', 'Ca kiểm thử lỗi thời'],
  ['stale_requirements', 'Stale requirements', 'Yêu cầu lỗi thời'],
  ['has_stale_link', 'Stale link', 'Liên kết lỗi thời'],
  ['item', 'Item', 'Hạng mục'],
  ['state', 'State', 'Tình trạng'],
  ['description', 'Description', 'Mô tả'],
  ['url', 'URL', 'Đường dẫn'],
];

const VALUES: readonly (readonly [ReportValueSet, string, string, string])[] = [
  ['status', 'covered', 'Covered', 'Đã có kiểm thử'],
  ['status', 'uncovered', 'Uncovered', 'Chưa có kiểm thử'],
  ['status', 'linked', 'Linked', 'Đã liên kết'],
  ['status', 'unlinked', 'Unlinked', 'Chưa liên kết'],
  ['status', 'stale_only', 'Stale only', 'Chỉ có liên kết lỗi thời'],
  ['stale_flag', 'true', 'Yes', 'Có'],
  ['stale_flag', 'false', 'No', 'Không'],
  ['state', 'draft', 'Draft', 'Bản nháp'],
  ['state', 'approved', 'Approved', 'Đã duyệt'],
  ['state', 'retired', 'Retired', 'Đã ngừng'],
  ['priority', 'critical', 'Critical', 'Nghiêm trọng'],
  ['priority', 'high', 'High', 'Cao'],
  ['priority', 'medium', 'Medium', 'Trung bình'],
  ['priority', 'low', 'Low', 'Thấp'],
  ['kind', 'user_story', 'User story', 'Câu chuyện người dùng'],
  ['kind', 'acceptance_criterion', 'Acceptance criterion', 'Tiêu chí chấp nhận'],
  ['kind', 'epic', 'Epic', 'Hạng mục lớn'],
  ['kind', 'spec_section', 'Spec section', 'Mục đặc tả'],
  ['kind', 'other', 'Other', 'Khác'],
];

describe('report column labels', () => {
  it('renders every header in both report languages', () => {
    for (const [key, english, vietnamese] of HEADERS) {
      expect(reportHeader('en', key)).toBe(english);
      expect(reportHeader('vi', key)).toBe(vietnamese);
      expect(vietnamese.length).toBeGreaterThan(0);
      expect(vietnamese).not.toBe(english);
    }
  });

  it('maps every closed-set value in both report languages', () => {
    for (const [set, code, english, vietnamese] of VALUES) {
      expect(reportValue('en', set, code)).toBe(english);
      expect(reportValue('vi', set, code)).toBe(vietnamese);
    }
  });

  it('returns an unknown code or unknown set unchanged, never blank', () => {
    expect(reportValue('en', 'status', 'archived')).toBe('archived');
    expect(reportValue('vi', 'priority', 'urgent')).toBe('urgent');
    expect(reportValue('vi', 'unknown_set' as ReportValueSet, 'raw_code')).toBe('raw_code');
    expect(reportValue('en', 'status', 'toString')).toBe('toString');
    expect(reportValue('en', 'priority', '__proto__')).toBe('__proto__');
    expect(reportValue('vi', 'kind', 'constructor')).toBe('constructor');
  });

  it('keeps one language keyed by the report, not by the interface locale', () => {
    expect(reportHeader('vi', 'id')).toBe('Mã');
    expect(reportHeader('en', 'id')).toBe('ID');
    expect(reportValue('vi', 'state', 'draft')).toBe('Bản nháp');
    expect(reportValue('en', 'state', 'draft')).toBe('Draft');
  });
});
