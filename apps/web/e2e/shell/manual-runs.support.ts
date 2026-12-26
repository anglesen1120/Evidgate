// Shared helpers of the manual-run browser specs: addresses, grant/variant queries, the request
// log, keyboard steps, upload interception and the words each locale announces.
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, type Page } from '@playwright/test';
import {
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

export const RUN = {
  open: '018f0000-0000-7000-8100-000000000001',
  closed: '018f0000-0000-7000-8100-000000000002',
  bound: '018f0000-0000-7000-8100-000000000003',
  closedBound: '018f0000-0000-7000-8100-000000000010',
  big: '018f0000-0000-7000-8100-000000000004',
  markup: '018f0000-0000-7000-8100-000000000005',
  linked: '018f0000-0000-7000-8100-000000000006',
  bigClosed: '018f0000-0000-7000-8100-000000000007',
  employee: '018f0000-0000-7000-8100-000000000008',
  draftBound: '018f0000-0000-7000-8100-000000000009',
} as const;

export const RELEASE = {
  active: '018f0000-0000-7000-8000-000000000091',
  draft: '018f0000-0000-7000-8000-0000000000d1',
  unknown: '018f0000-0000-7000-8000-0000000000d2',
  unreadable: '018f0000-0000-7000-8000-0000000000d3',
} as const;

export const ENV_REVISION = '018f0000-0000-7000-8000-0000000000c1';

export const GRANT = {
  write: 'manual-run-write',
  read: 'manual-run-read',
  none: 'manual-run-no-read',
} as const;

export type GrantName = keyof typeof GRANT;

export const WRITE_GRANTS = 'fixture.variant.listPermissions=manual-run-write';

export const STATUS = {
  en: {
    passed: 'Passed',
    failed: 'Failed',
    blocked: 'Blocked',
    skipped: 'Skipped',
    open: 'Open',
    closed: 'Closed',
  },
  vi: {
    passed: 'Đạt',
    failed: 'Không đạt',
    blocked: 'Bị chặn',
    skipped: 'Bỏ qua',
    open: 'Đang mở',
    closed: 'Đã đóng',
  },
} as const;

export const WORDS = {
  en: {
    startedTitle: 'Run started',
    startedLine: (n: number, retired: number, notApproved: number) =>
      `Run started with ${n} cases. Left out: ${retired} retired, ${notApproved} not approved.`,
    startedNone: (n: number) => `Run started with ${n} cases. No case was left out.`,
    readOnly: 'Your role can view manual runs but cannot change them.',
    createRefused: 'Your role cannot start a manual run.',
    createInvalid: 'No approved case in this selection, or more than 500. Nothing was created.',
    conflictClosed: 'Someone closed this run. Your result was not saved.',
    resultUnknown: "We don't know whether this result was saved.",
    resultRefused: 'The result was not saved.',
    resultStillSaving: 'Still saving',
    closeFinal: 'Closing is final.',
    closeDone: 'Run closed.',
    receiptTitle: 'Closed',
    filesLimit: 'You can attach at most 10 files to one result.',
    filesReady: 'Ready',
    filesUploading: 'Uploading',
    filesChecking: 'Checking the file',
    filesFailed: 'Upload failed',
    filesExpired: 'The upload link expired',
    filesRefused: 'Refused',
    filesScanPending: 'Ready. Security scan pending; you can record now.',
    filesFlagged: 'Blocked by the security scan',
    filesAvailable: 'Available',
    filesScanning: 'Security scan in progress',
    filesGone: 'Expired',
    filesUnfinished: 'Not finished',
    filesSensitive: 'Your role cannot download this sensitive file.',
    filesUnavailable: 'No longer usable',
    listEmpty: 'No manual runs yet',
    listTitle: 'Manual runs',
    createTitle: 'New manual run',
    createSubmit: 'Start run',
    noteLabel: 'Note (optional)',
    shortcutToggle: 'Single-key shortcuts',
    boundSeparate: 'The release decision is made separately.',
    unboundClose: 'Not bound to a release: usable in reports, not release evidence.',
    blockedWait: (n: number) => `Wait for or remove ${n} files.`,
    savedAnnounce: (status: string, notExecuted: number) =>
      `Saved: ${status}. ${notExecuted} not executed.`,
    caseAnnounce: (position: number, total: number) => `Case ${position} of ${total}:`,
  },
  vi: {
    startedTitle: 'Đã tạo lượt chạy',
    startedLine: (n: number, retired: number, notApproved: number) =>
      `Đã tạo lượt chạy với ${n} ca. Bỏ ra: ${retired} đã ngừng dùng, ${notApproved} chưa duyệt.`,
    startedNone: (n: number) => `Đã tạo lượt chạy với ${n} ca. Không bỏ ra ca nào.`,
    readOnly: 'Vai trò của bạn chỉ được xem, không thể thay đổi lượt chạy thủ công.',
    createRefused: 'Vai trò của bạn không được bắt đầu lượt chạy thủ công.',
    createInvalid: 'Lựa chọn không có ca đã duyệt, hoặc nhiều hơn 500 ca. Chưa tạo gì.',
    conflictClosed: 'Lượt chạy đã bị người khác đóng. Kết quả của bạn chưa được lưu.',
    resultUnknown: 'Chưa rõ kết quả đã được lưu hay chưa.',
    resultRefused: 'Kết quả chưa được lưu.',
    resultStillSaving: 'Đang lưu',
    closeFinal: 'Đóng là không thể hoàn tác.',
    closeDone: 'Đã đóng lượt chạy.',
    receiptTitle: 'Đã đóng',
    filesLimit: 'Mỗi kết quả chỉ đính kèm tối đa 10 tệp.',
    filesReady: 'Sẵn sàng',
    filesUploading: 'Đang tải lên',
    filesChecking: 'Đang kiểm tra tệp',
    filesFailed: 'Tải lên thất bại',
    filesExpired: 'Liên kết tải lên đã hết hạn',
    filesRefused: 'Bị từ chối',
    filesScanPending: 'Sẵn sàng. Đang chờ quét bảo mật; bạn có thể ghi kết quả ngay.',
    filesFlagged: 'Bị chặn bởi quét bảo mật',
    filesAvailable: 'Sẵn dùng',
    filesScanning: 'Đang quét bảo mật',
    filesGone: 'Hết hạn',
    filesUnfinished: 'Chưa xong',
    filesSensitive: 'Vai trò của bạn không được tải tệp nhạy cảm này.',
    filesUnavailable: 'Không còn dùng được',
    listEmpty: 'Chưa có lượt chạy thủ công',
    listTitle: 'Lượt chạy thủ công',
    createTitle: 'Lượt chạy thủ công mới',
    createSubmit: 'Bắt đầu chạy',
    noteLabel: 'Ghi chú (không bắt buộc)',
    shortcutToggle: 'Phím tắt một phím',
    boundSeparate: 'Quyết định phát hành được đưa ra riêng.',
    unboundClose:
      'Không gắn bản phát hành: dùng được trong báo cáo, không là bằng chứng phát hành.',
    blockedWait: (n: number) => `Hãy chờ hoặc gỡ ${n} tệp.`,
    savedAnnounce: (status: string, notExecuted: number) =>
      `Đã lưu: ${status}. Còn ${notExecuted} ca chưa thực hiện.`,
    caseAnnounce: (position: number, total: number) => `Ca ${position}/${total}:`,
  },
} as const;

export function variant(operation: string, name: string): string {
  return `fixture.variant.${operation}=${name}`;
}

export function grant(grantName: GrantName): string {
  return variant('listPermissions', GRANT[grantName]);
}

/** `/orgs/:org/projects/:project/authoring/manual-runs...` under one locale bundle. */
export function manualPath(
  locale: ShellLocale,
  suffix = '',
  queries: readonly string[] = [],
): string {
  const base = localePath(
    locale,
    `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring/manual-runs${suffix}`,
  );
  return withVariants(base, queries);
}

export function runPath(
  locale: ShellLocale,
  runId: string,
  queries: readonly string[] = [],
  position?: number,
): string {
  const suffix = position === undefined ? `/${runId}` : `/${runId}?case=${position}`;
  return manualPath(locale, suffix, queries);
}

export function newRunPath(locale: ShellLocale, queries: readonly string[] = []): string {
  return manualPath(locale, '/new', queries);
}

/** The same screen at the address where releases are open, the only one that offers them. */
export function withReleases(path: string): string {
  return path.replace('/orgs/', '/dev/releases/orgs/');
}

export async function openList(
  page: Page,
  locale: ShellLocale,
  queries: readonly string[] = [grant('write')],
): Promise<void> {
  await page.goto(manualPath(locale, '', queries));
}

export async function openCreate(
  page: Page,
  locale: ShellLocale,
  queries: readonly string[] = [grant('write')],
): Promise<void> {
  await page.goto(newRunPath(locale, queries));
}

export async function openRun(
  page: Page,
  locale: ShellLocale,
  runId: string,
  queries: readonly string[] = [grant('write')],
  position?: number,
): Promise<void> {
  await page.goto(runPath(locale, runId, queries, position));
  await expect(page.locator('[data-case-heading]')).toBeVisible();
}

export async function waitRunReady(page: Page): Promise<void> {
  await expect(page.locator('[data-case-heading]')).toBeVisible();
  await expect(page.locator('[data-run-facts]')).toBeVisible();
}

export interface FixtureCall {
  readonly method: string;
  readonly url: string;
  readonly headers: Readonly<Record<string, readonly string[]>>;
}

export async function fixtureLog(page: Page): Promise<readonly FixtureCall[]> {
  return page.evaluate(() => {
    const log = window.__evidgateFixtureRequests;
    return log ?? [];
  });
}

export function matching(
  log: readonly FixtureCall[],
  method: string,
  pattern: RegExp,
): FixtureCall[] {
  return log.filter((call) => call.method === method && pattern.test(call.url));
}

export async function liveStatus(page: Page): Promise<string> {
  return (await page.getByRole('status').last().innerText()).trim();
}

export async function expectAnnounced(page: Page, text: string | RegExp): Promise<void> {
  await expect(page.getByRole('status').last()).toContainText(text);
}

export async function typeInto(page: Page, selector: string, text: string): Promise<void> {
  await page.locator(selector).focus();
  await page.keyboard.type(text);
}

/** Opens the hlm-select at `trigger` and chooses the option at `index` by keyboard. */
export async function chooseByKeyboard(page: Page, trigger: string, index: number): Promise<void> {
  await page.locator(trigger).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option').first()).toBeVisible();
  await page.keyboard.press('Home');
  await page.waitForTimeout(60);
  for (let step = 0; step < index; step += 1) {
    await page.keyboard.press('ArrowDown');
    await page.waitForTimeout(60);
  }
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option')).toHaveCount(0);
  await expect(page.locator(trigger)).toBeFocused();
}

export async function focusedOn(page: Page, selector: string): Promise<boolean> {
  return page.evaluate((s) => document.activeElement?.matches(s) === true, selector);
}

export async function expectFocus(page: Page, selector: string): Promise<void> {
  await expect
    .poll(() => focusedOn(page, selector), { message: `focus should be on ${selector}` })
    .toBe(true);
}

/** Fulfils the same-origin presigned PUT; the URL suffix selects its outcome. */
export async function installUploads(
  page: Page,
  options: { readonly delayMs?: number } = {},
): Promise<{ readonly puts: string[] }> {
  const puts: string[] = [];
  const flakySeen = new Set<string>();
  const delay = options.delayMs ?? 1200;
  await page.route('**/fixture-storage/**', async (route) => {
    const request = route.request();
    if (request.method() !== 'PUT') {
      await route
        .fulfill({ status: 200, headers: { 'Access-Control-Allow-Origin': '*' } })
        .catch(() => undefined);
      return;
    }
    const url = request.url();
    puts.push(url);
    const suffix = url.split('/').at(-1) ?? 'file';
    try {
      if (suffix === 'refused') {
        await route.fulfill({ status: 500, body: 'storage refused' });
        return;
      }
      if (suffix === 'flaky' && !flakySeen.has(url)) {
        flakySeen.add(url);
        await route.fulfill({ status: 500, body: 'try again' });
        return;
      }
      if (suffix === 'slow' || suffix === 'delayed') {
        await new Promise<void>((resolve) => {
          setTimeout(resolve, delay);
        });
      }
      await route.fulfill({ status: 200, body: '' });
    } catch {
      // The page cancelled the upload: the route is already gone.
    }
  });
  return { puts };
}

/** Fulfils the download host so opening the URL never leaves the test. */
export async function installDownloads(page: Page): Promise<void> {
  await page.route('https://fixture-download.invalid/**', (route) =>
    route.fulfill({
      status: 200,
      headers: { 'Content-Type': 'application/octet-stream' },
      body: 'fixture-download',
    }),
  );
}

const PNG_BYTES = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
);

export function pngFile(
  name: string,
  bytes: Buffer = PNG_BYTES,
): {
  name: string;
  mimeType: string;
  buffer: Buffer;
} {
  return { name, mimeType: 'image/png', buffer: bytes };
}

/** Presses a single key after focusing the body/case heading so no field consumes it. */
export async function pressKey(page: Page, key: string): Promise<void> {
  await page.locator('[data-case-heading]').focus();
  await page.keyboard.press(key);
}

export async function expectHeadingOrder(page: Page, context: string): Promise<void> {
  const levels = await page.locator('#main-content').evaluate((main) =>
    [...main.querySelectorAll('h1, h2, h3, h4, h5, h6')]
      .filter((heading) => {
        const style = getComputedStyle(heading);
        const box = heading.getBoundingClientRect();
        return style.display !== 'none' && box.width > 0 && box.height > 0;
      })
      .map((heading) => Number(heading.tagName.slice(1))),
  );
  expect(levels.length, `${context} has headings`).toBeGreaterThan(0);
  expect(levels[0], `${context} starts at h1`).toBe(1);
  for (let index = 1; index < levels.length; index += 1) {
    expect(
      levels[index] ?? 9,
      `${context}: heading h${levels[index]} follows h${levels[index - 1]} (levels ${levels.join(',')})`,
    ).toBeLessThanOrEqual((levels[index - 1] ?? 0) + 1);
  }
}

export function shotsDir(): string {
  return process.env['MANUAL_RUN_SHOTS_DIR'] ?? join(tmpdir(), 'manual-run-shots');
}
