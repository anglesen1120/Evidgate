// Seed data for the tracker-connection fixture: Jira sites, Linear teams, one page of issues that
// spans a cursor, and the sync status of a connection that already ran once. Names carry
// Vietnamese diacritics and long titles so the pages are laid out against realistic text.
import type {
  TrackerImportPreviewItem,
  TrackerResourceDto,
  TrackerSyncCountsDto,
  TrackerSyncStatusDto,
} from '@evidgate/sdk';
import { seedInstant } from './fixture-requirement-seed';

export const JIRA_RESOURCES: readonly TrackerResourceDto[] = [
  { id: 'jira-site-1', name: 'Công ty Cổ phần Thương mại Điện tử Minh Châu — Kênh bán hàng' },
  { id: 'jira-site-2', name: 'Trung tâm Nghiên cứu và Phát triển Sản phẩm Hà Nội' },
];

export const LINEAR_RESOURCES: readonly TrackerResourceDto[] = [
  { id: 'linear-team-1', name: 'Đội Phát triển Nền tảng và Hạ tầng Thanh toán' },
  { id: 'linear-team-2', name: 'Nhóm Chăm sóc Khách hàng và Vận hành Kho hàng' },
];

export const JIRA_SCOPES: readonly string[] = [
  'read:jira-work',
  'read:jira-user',
  'offline_access',
];

export const LINEAR_SCOPES: readonly string[] = ['read', 'issues:create'];

export const PAGE_SIZE = 4;

/** Eight seeded issues (five mapped to requirements, three tracker items), enough for two pages. */
export const SEED_ISSUES: readonly TrackerImportPreviewItem[] = [
  {
    key: 'PAY-101',
    kind: 'epic',
    title: 'Quản lý giỏ hàng và thanh toán trực tuyến cho khách hàng doanh nghiệp',
    body_excerpt:
      'Khách hàng doanh nghiệp cần thêm nhiều sản phẩm vào giỏ hàng, áp dụng mã giảm giá và thanh toán một lần.',
    acceptance_criteria_count: 2,
    becomes: 'requirement',
  },
  {
    key: 'PAY-102',
    kind: 'story',
    title: 'Đặt lại mật khẩu qua thư điện tử khi tài khoản bị khóa tạm thời',
    body_excerpt: 'Người dùng nhận liên kết đặt lại mật khẩu có hiệu lực mười lăm phút.',
    acceptance_criteria_count: 3,
    becomes: 'requirement',
  },
  {
    key: 'PAY-103',
    kind: 'story',
    title: 'Xuất hóa đơn điện tử cho đơn hàng đã hoàn tất thanh toán',
    body_excerpt: 'Hóa đơn ghi rõ mã số thuế, địa chỉ xuất hóa đơn và tổng tiền đã thanh toán.',
    acceptance_criteria_count: 4,
    becomes: 'requirement',
  },
  {
    key: 'PAY-104',
    kind: 'bug',
    title: 'Màn hình chi tiết đơn hàng hiển thị sai số lượng khi sản phẩm vượt quá chín mươi chín',
    body_excerpt: 'Số lượng hiển thị thành 10 và tổng tiền bị thiếu một mặt hàng.',
    acceptance_criteria_count: 0,
    becomes: 'tracker_item',
  },
  {
    key: 'PAY-105',
    kind: 'story',
    title: 'Thông báo trạng thái giao hàng qua tin nhắn khi đơn hàng đã đến bưu cục',
    body_excerpt: 'Người dùng nhận tin nhắn mỗi khi đơn hàng chuyển sang trạng thái mới.',
    acceptance_criteria_count: 2,
    becomes: 'requirement',
  },
  {
    key: 'PAY-106',
    kind: 'other',
    title: 'Tài liệu hướng dẫn cấu hình cổng thanh toán cho quản trị viên',
    body_excerpt: 'Các bước cấu hình khóa bí mật và chứng chỉ cho cổng thanh toán.',
    acceptance_criteria_count: 0,
    becomes: 'tracker_item',
  },
  {
    key: 'PAY-107',
    kind: 'epic',
    title: 'Báo cáo doanh thu theo kênh bán hàng và theo khu vực tỉnh thành',
    body_excerpt: 'Báo cáo lọc được theo khoảng thời gian, kênh bán hàng và tỉnh thành.',
    acceptance_criteria_count: 1,
    becomes: 'requirement',
  },
  {
    key: 'PAY-108',
    kind: 'bug',
    title: 'Nút thanh toán bị vô hiệu hóa khi tổng tiền bằng không và đơn hàng có mã giảm giá',
    body_excerpt: 'Nút thanh toán không phản hồi, trang không hiển thị thông báo lỗi.',
    acceptance_criteria_count: 0,
    becomes: 'tracker_item',
  },
];

export const ZERO_COUNTS: TrackerSyncCountsDto = {
  read: 0,
  created: 0,
  updated: 0,
  unchanged: 0,
  items_only: 0,
  skipped: 0,
  removed: 0,
};

/** Sync status before the first run: idle, no times, zero counts. */
export function neverSynced(): TrackerSyncStatusDto {
  return {
    state: 'idle',
    trigger: null,
    next_sync_at: null,
    last_finished_at: null,
    last_completed_at: null,
    last_outcome: null,
    last_reason: null,
    last_counts: { ...ZERO_COUNTS },
  };
}

/** Sync status of a connection whose scheduled run completed cleanly an hour ago. */
export function seededSyncStatus(): TrackerSyncStatusDto {
  return {
    state: 'idle',
    trigger: null,
    next_sync_at: seedInstant(24 * 60),
    last_finished_at: seedInstant(-60),
    last_completed_at: seedInstant(-60),
    last_outcome: 'completed',
    last_reason: null,
    last_counts: {
      read: 12,
      created: 5,
      updated: 2,
      unchanged: 4,
      items_only: 1,
      skipped: 0,
      removed: 0,
    },
  };
}
