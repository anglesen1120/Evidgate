// Every refusal and every server state of a filing says its own words, in both locales: what was
// refused, whether anything was filed, the one action offered, and what is announced.
import { expect, test } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  announcer,
  createCount,
  dialog,
  entry,
  filingCalls,
  keysOf,
  openDialog,
  openPreview,
  primary,
} from './tracker-filing.support';
import { LOCALES, type ShellLocale } from './support';

type Words = Readonly<Record<ShellLocale, string>>;

interface Refusal {
  readonly variant: string;
  readonly words: Words;
  /** The one action offered besides Close; absent when there is none. */
  readonly action?: Words;
  /** A link to the Integrations page is offered. */
  readonly integrations?: true;
}

const NOTHING_FILED: Words = { en: 'Nothing was filed.', vi: 'Chưa có lỗi nào được tạo.' };
const CLOSE_REFRESH: Words = { en: 'Close and refresh', vi: 'Đóng và tải lại' };
const TRY_AGAIN: Words = { en: 'Try again', vi: 'Thử lại' };
const CHECK_AGAIN: Words = { en: 'Check again', vi: 'Kiểm tra lại' };
const LOAD_PREVIEW: Words = { en: 'Load preview again', vi: 'Tải lại bản xem trước' };

const NOT_FAILED: Words = {
  en: 'This result is no longer a failure.',
  vi: 'Kết quả này không còn là không đạt.',
};
const CONTENT_REFUSED: Words = {
  en: 'Evidgate cannot send the text of this result to a tracker.',
  vi: 'Evidgate không thể gửi nội dung của kết quả này tới công cụ theo dõi.',
};
const WRITE_DISABLED: Words = {
  en: 'Issue creation is not allowed on this Jira Cloud connection.',
  vi: 'Kết nối Jira Cloud này chưa được phép tạo issue.',
};
const REAUTH: Words = {
  en: 'The Jira Cloud connection has to be authorised again.',
  vi: 'Cần cấp quyền lại cho kết nối Jira Cloud.',
};
const TARGET_MISSING: Words = {
  en: 'The import selection does not name one Jira project. Choose exactly one on Integrations.',
  vi: 'Phần chọn để nhập chưa chỉ ra một dự án Jira duy nhất. Hãy chọn đúng một dự án ở trang Tích hợp.',
};
const PROVIDER_UNAVAILABLE: Words = {
  en: 'Jira Cloud is not available for filing on this Evidgate installation. Ask your administrator.',
  vi: 'Jira Cloud hiện không dùng để tạo lỗi được trên bản cài đặt Evidgate này. Hãy hỏi quản trị viên.',
};
const NOT_FOUND: Words = {
  en: 'This result or connection was not found.',
  vi: 'Không tìm thấy kết quả hoặc kết nối này.',
};
const TOO_LARGE: Words = {
  en: 'The text of this result is too large to send.',
  vi: 'Nội dung của kết quả này quá lớn để gửi.',
};
const FORBIDDEN: Words = {
  en: 'You do not have permission to file bugs in this project.',
  vi: 'Bạn không có quyền tạo lỗi trong dự án này.',
};
const UNKNOWN: Words = {
  en: 'Something went wrong. Request id: ',
  vi: 'Đã xảy ra lỗi. Mã yêu cầu: ',
};

const SHARED: readonly Refusal[] = [
  { variant: 'write-disabled', words: WRITE_DISABLED, integrations: true },
  { variant: 'reauth-required', words: REAUTH, integrations: true },
  { variant: 'target-missing', words: TARGET_MISSING, integrations: true },
  { variant: 'provider-unavailable', words: PROVIDER_UNAVAILABLE },
  { variant: 'content-refused', words: CONTENT_REFUSED },
  { variant: 'not-found', words: NOT_FOUND },
  { variant: 'payload-too-large', words: TOO_LARGE },
  { variant: 'forbidden', words: FORBIDDEN },
];

const PREVIEW_REFUSALS: readonly Refusal[] = [
  ...SHARED,
  { variant: 'not-failed', words: NOT_FAILED, action: CLOSE_REFRESH },
  {
    variant: 'superseded',
    words: {
      en: 'A newer result replaced this one.',
      vi: 'Đã có kết quả mới thay thế kết quả này.',
    },
    action: CLOSE_REFRESH,
  },
  {
    variant: 'unavailable',
    words: { en: 'The preview did not load.', vi: 'Không tải được bản xem trước.' },
    action: TRY_AGAIN,
  },
  { variant: 'unknown-code', words: UNKNOWN, action: TRY_AGAIN },
];

const CREATE_REFUSALS: readonly Refusal[] = [
  ...SHARED,
  { variant: 'not-failed', words: NOT_FAILED, action: CLOSE_REFRESH },
  { variant: 'bad-key', words: UNKNOWN },
  { variant: 'unknown-code', words: UNKNOWN },
];

// Whatever state a test ends in is one a person can be left in, so it is scanned too.
test.afterEach(async ({ page }) => {
  // A tall window keeps the sticky result bar off controls a reader would scroll to.
  await page.setViewportSize({ width: 1280, height: 1600 });
  await expectNoA11yViolations(page, test.info().title);
});

async function expectRefusal(
  page: Parameters<typeof dialog>[0],
  locale: ShellLocale,
  refusal: Refusal,
): Promise<void> {
  const message = dialog(page).locator('[data-filing-message]');
  await expect(message).toContainText(refusal.words[locale]);
  await expect(message).toContainText(NOTHING_FILED[locale]);
  await expect(message).toBeFocused();
  await expect(announcer(page)).toContainText(refusal.words[locale]);
  if (refusal.action) await expect(primary(page)).toHaveText(refusal.action[locale]);
  else await expect(primary(page)).toHaveCount(0);
  await expect(dialog(page).locator('[data-filing-integrations]')).toHaveCount(
    refusal.integrations ? 1 : 0,
  );
  await expect(message).not.toContainText(/tracker_[a-z_]+|409|422|403/);
}

for (const locale of LOCALES) {
  for (const refusal of PREVIEW_REFUSALS) {
    test(`preview refusal ${refusal.variant} (${locale})`, async ({ page }) => {
      await openDialog(page, { locale, preview: refusal.variant });
      await expectRefusal(page, locale, refusal);
      await expect(dialog(page).locator('app-filing-preview')).toHaveCount(0);
      expect(await createCount(page)).toBe(0);
    });
  }

  for (const refusal of CREATE_REFUSALS) {
    test(`create refusal ${refusal.variant} (${locale})`, async ({ page }) => {
      await openPreview(page, { locale, create: refusal.variant });
      await primary(page).click();
      await expectRefusal(page, locale, refusal);
      expect(await createCount(page)).toBe(1);
    });
  }

  for (const variant of ['internal', 'unavailable']) {
    test(`a create answered ${variant} is a lost answer (${locale})`, async ({ page }) => {
      await openPreview(page, { locale, create: variant });
      await primary(page).click();
      const message = dialog(page).locator('[data-filing-message]');
      await expect(message).toContainText(
        locale === 'en' ? 'No answer was received' : 'Không nhận được phản hồi',
      );
      await expect(message).not.toContainText(NOTHING_FILED[locale]);
      await expect(primary(page)).toHaveText(CHECK_AGAIN[locale]);
    });
  }

  test(`a throttled create waits and does not send early (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'throttled-30' });
    await primary(page).click();
    const wait = dialog(page).locator('app-retry-after');
    await expect(wait).toBeVisible();
    await expect(wait).toContainText(/\d+/);
    await expect(wait.getByRole('button')).toBeDisabled();
    await expect(primary(page)).toHaveCount(0);
    expect(await createCount(page)).toBe(1);
  });

  test(`a short wait lets the same call go again (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'throttled-1' });
    await primary(page).click();
    const retry = dialog(page).locator('app-retry-after button');
    await expect(retry).toBeEnabled({ timeout: 10_000 });
    await retry.click();
    await expect.poll(() => createCount(page)).toBe(2);
    const { creates } = await filingCalls(page);
    const [first, second] = keysOf(creates);
    expect(second).toBe(first);
  });
}

for (const [variant, status] of [
  ['unauthorized', 'preview'],
  ['unauthorized', 'create'],
] as const) {
  test(`a session that ended on ${status} closes the dialog with the issue text`, async ({
    page,
  }) => {
    if (status === 'preview') await openDialog(page, { preview: variant });
    else {
      await openPreview(page, { create: variant });
      await primary(page).click();
    }
    await expect(dialog(page)).toHaveCount(0);
  });
}

interface ServerState {
  readonly variant: string;
  readonly title: Words;
  readonly detail: Words;
  readonly action?: Words;
}

const REFUSED_TITLE: Words = { en: 'The bug was not filed.', vi: 'Lỗi chưa được tạo.' };
const FINISH_LINK: Words = { en: 'Finish the link', vi: 'Hoàn tất liên kết' };
const LOST_TITLE: Words = {
  en: 'The answer from Jira Cloud was lost.',
  vi: 'Mất phản hồi từ Jira Cloud.',
};

const SERVER_STATES: readonly ServerState[] = [
  {
    variant: 'created',
    title: { en: 'Bug created: PAY-601', vi: 'Đã tạo lỗi: PAY-601' },
    detail: {
      en: 'The link back to Evidgate is not confirmed yet.',
      vi: 'Liên kết về Evidgate chưa được xác nhận.',
    },
  },
  {
    variant: 'linked',
    title: { en: 'Bug created: PAY-601', vi: 'Đã tạo lỗi: PAY-601' },
    detail: {
      en: 'The issue in Jira Cloud links back to this result.',
      vi: 'Issue trên Jira Cloud đã có liên kết về kết quả này.',
    },
  },
  {
    variant: 'link-failed',
    title: { en: 'Bug created: PAY-601', vi: 'Đã tạo lỗi: PAY-601' },
    detail: {
      en: 'The issue exists, but the link back to Evidgate was not added.',
      vi: 'Issue đã có, nhưng chưa thêm được liên kết về Evidgate.',
    },
    action: FINISH_LINK,
  },
  {
    variant: 'unknown',
    title: LOST_TITLE,
    detail: {
      en: 'Evidgate cannot tell whether the issue was created.',
      vi: 'Evidgate không biết issue đã được tạo hay chưa.',
    },
    action: CHECK_AGAIN,
  },
  {
    variant: 'refused',
    title: REFUSED_TITLE,
    detail: {
      en: 'Jira Cloud refused the issue. The Jira project needs an issue type named Bug and a Labels field.',
      vi: 'Jira Cloud đã từ chối issue. Dự án Jira cần có loại issue tên là Bug và trường Labels.',
    },
    action: LOAD_PREVIEW,
  },
  {
    variant: 'refused-write-disabled',
    title: REFUSED_TITLE,
    detail: {
      en: 'Issue creation is not allowed on this connection.',
      vi: 'Kết nối này chưa được phép tạo issue.',
    },
  },
  {
    variant: 'refused-token-unavailable',
    title: REFUSED_TITLE,
    detail: {
      en: 'Evidgate could not use its access to Jira Cloud.',
      vi: 'Evidgate không dùng được quyền truy cập Jira Cloud.',
    },
  },
  {
    variant: 'refused-preview-changed',
    title: REFUSED_TITLE,
    detail: {
      en: 'The text changed before it was sent.',
      vi: 'Nội dung đã thay đổi trước khi gửi.',
    },
    action: LOAD_PREVIEW,
  },
  {
    variant: 'refused-source-not-failed',
    title: REFUSED_TITLE,
    detail: NOT_FAILED,
    action: CLOSE_REFRESH,
  },
];

for (const locale of LOCALES) {
  for (const state of SERVER_STATES) {
    test(`server answer ${state.variant} (${locale})`, async ({ page }) => {
      await openPreview(page, { locale, create: state.variant });
      await primary(page).click();
      const message = dialog(page).locator('[data-filing-message]');
      await expect(message).toContainText(state.title[locale]);
      await expect(message).toContainText(state.detail[locale]);
      await expect(message).toBeFocused();
      await expect(announcer(page)).toContainText(state.title[locale]);
      if (state.action) await expect(primary(page)).toHaveText(state.action[locale]);
      else await expect(primary(page)).toHaveCount(0);
    });
  }

  test(`an unknown filing is found by a check with the same key (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'unknown' });
    await primary(page).click();
    await expect(primary(page)).toHaveText(CHECK_AGAIN[locale]);
    await primary(page).click();
    await expect(dialog(page).locator('[data-filing-message]')).toContainText(
      locale === 'en' ? 'This result is filed as PAY-601.' : 'đã được tạo thành lỗi PAY-601',
    );
    const { creates } = await filingCalls(page);
    expect(creates).toHaveLength(2);
    expect(keysOf(creates)[1]).toBe(keysOf(creates)[0]);
  });

  test(`a check that still finds nothing says so (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'unknown-stuck' });
    await primary(page).click();
    await expect(primary(page)).toHaveText(CHECK_AGAIN[locale]);
    await primary(page).click();
    await expect(announcer(page)).toHaveText(
      locale === 'en' ? 'Still no answer from Jira Cloud.' : 'Vẫn chưa có phản hồi từ Jira Cloud.',
    );
    await expect.poll(() => createCount(page)).toBe(2);
  });

  test(`finishing the link keeps the key and ends linked (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'link-failed' });
    await primary(page).click();
    await expect(primary(page)).toHaveText(FINISH_LINK[locale]);
    await primary(page).click();
    await expect(dialog(page).locator('[data-filing-message]')).toContainText(
      locale === 'en' ? 'links back to this result' : 'đã có liên kết về kết quả này',
    );
    const { creates } = await filingCalls(page);
    expect(keysOf(creates)[1]).toBe(keysOf(creates)[0]);
  });

  test(`a reserved filing is polled until it exists (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'reserved' });
    await primary(page).click();
    const message = dialog(page).locator('[data-filing-message]');
    await expect(message).toContainText(
      locale === 'en' ? 'Still sending to Jira Cloud…' : 'Vẫn đang gửi tới Jira Cloud…',
    );
    await expect(message).toContainText(
      locale === 'en' ? 'This window checks automatically.' : 'Cửa sổ này tự kiểm tra.',
    );
    await expect(primary(page)).toHaveCount(0);
    await expect(message).toContainText(
      locale === 'en' ? 'Bug created: PAY-601' : 'Đã tạo lỗi: PAY-601',
      { timeout: 15_000 },
    );
    const { creates, reads } = await filingCalls(page);
    expect(creates).toHaveLength(1);
    expect(reads.length).toBeGreaterThanOrEqual(2);
  });

  test(`a reserved read that turns unknown says the answer was lost (${locale})`, async ({
    page,
  }) => {
    await openPreview(page, { locale, create: 'reserved-expired' });
    await primary(page).click();
    await expect(dialog(page).locator('[data-filing-message]')).toContainText(LOST_TITLE[locale], {
      timeout: 15_000,
    });
  });

  test(`polling stops after ten reads and offers a check (${locale})`, async ({ page }) => {
    await page.clock.install();
    await openPreview(page, { locale, create: 'reserved-stuck' });
    await primary(page).click();
    const message = dialog(page).locator('[data-filing-message]');
    await expect(message).toContainText(
      locale === 'en' ? 'Still sending' : 'Vẫn đang gửi tới Jira Cloud',
    );
    await page.clock.runFor(30_000);
    await expect(message).toContainText(
      locale === 'en' ? 'No result from Jira Cloud yet.' : 'Chưa có kết quả từ Jira Cloud.',
    );
    await expect(primary(page)).toHaveText(CHECK_AGAIN[locale]);
    expect((await filingCalls(page)).reads).toHaveLength(10);
    await page.clock.runFor(30_000);
    expect((await filingCalls(page)).reads).toHaveLength(10);
    // The scan needs real frames.
    await page.clock.resume();
  });
}

test('closing and refreshing a superseded result reads the run again', async ({ page }) => {
  await openDialog(page, { preview: 'superseded' });
  await primary(page).click();
  await expect(dialog(page)).toHaveCount(0);
  await expect(entry(page)).toBeVisible();
});
