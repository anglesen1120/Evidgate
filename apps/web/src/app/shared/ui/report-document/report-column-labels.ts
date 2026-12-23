// Mirrors ReportColumnLabels.cs. The words belong to the REPORT's pinned language, not the
// interface locale, so this is a plain table (no $localize) and e2e/shell/report-column-labels.spec.ts
// fails when either side drifts. Keep one `key: ['English', 'Tiếng Việt']` entry per line.

export type ReportLanguage = 'en' | 'vi';

type LabelPair = readonly [english: string, vietnamese: string];

const HEADERS = {
  id: ['ID', 'Mã'],
  title: ['Title', 'Tiêu đề'],
  kind: ['Kind', 'Loại'],
  ref: ['Reference', 'Tham chiếu'],
  version_no: ['Version', 'Phiên bản'],
  current_version_no: ['Current version', 'Phiên bản hiện tại'],
  priority: ['Priority', 'Ưu tiên'],
  checklist_items: ['Checklist items', 'Mục checklist'],
  cases: ['Cases', 'Ca kiểm thử'],
  total_cases: ['Total cases', 'Tổng số ca kiểm thử'],
  status: ['Status', 'Trạng thái'],
  stale_cases: ['Stale cases', 'Ca kiểm thử lỗi thời'],
  stale_requirements: ['Stale requirements', 'Yêu cầu lỗi thời'],
  has_stale_link: ['Stale link', 'Liên kết lỗi thời'],
  item: ['Item', 'Hạng mục'],
  state: ['State', 'Tình trạng'],
  description: ['Description', 'Mô tả'],
  url: ['URL', 'Đường dẫn'],
} as const satisfies Readonly<Record<string, LabelPair>>;

export type ReportHeaderKey = keyof typeof HEADERS;
export type ReportValueSet = 'status' | 'stale_flag' | 'state' | 'priority' | 'kind';

const VALUES: Readonly<Record<ReportValueSet, Readonly<Record<string, LabelPair>>>> = {
  status: {
    covered: ['Covered', 'Đã có kiểm thử'],
    uncovered: ['Uncovered', 'Chưa có kiểm thử'],
    linked: ['Linked', 'Đã liên kết'],
    unlinked: ['Unlinked', 'Chưa liên kết'],
    stale_only: ['Stale only', 'Chỉ có liên kết lỗi thời'],
  },
  stale_flag: {
    true: ['Yes', 'Có'],
    false: ['No', 'Không'],
  },
  state: {
    draft: ['Draft', 'Bản nháp'],
    approved: ['Approved', 'Đã duyệt'],
    retired: ['Retired', 'Đã ngừng'],
  },
  priority: {
    critical: ['Critical', 'Nghiêm trọng'],
    high: ['High', 'Cao'],
    medium: ['Medium', 'Trung bình'],
    low: ['Low', 'Thấp'],
  },
  kind: {
    user_story: ['User story', 'Câu chuyện người dùng'],
    acceptance_criterion: ['Acceptance criterion', 'Tiêu chí chấp nhận'],
    epic: ['Epic', 'Hạng mục lớn'],
    spec_section: ['Spec section', 'Mục đặc tả'],
    other: ['Other', 'Khác'],
  },
};

/** A column header in the report's language. */
export function reportHeader(language: ReportLanguage, key: ReportHeaderKey): string {
  const pair = HEADERS[key];
  return language === 'vi' ? pair[1] : pair[0];
}

/** A closed-set value in the report's language; a code the table does not know is shown unchanged. */
export function reportValue(language: ReportLanguage, set: ReportValueSet, code: string): string {
  if (!Object.hasOwn(VALUES, set)) {
    return code;
  }
  const values = VALUES[set];
  const pair = Object.hasOwn(values, code) ? values[code] : undefined;
  if (pair === undefined) {
    return code;
  }
  return language === 'vi' ? pair[1] : pair[0];
}
