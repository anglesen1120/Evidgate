// Every reason the role profile routes can answer, in both product languages. An unknown token
// gets one neutral sentence: the server's own word is never shown as if it were copy.

export type CopyLocale = 'vi' | 'en';

export const ROLE_PROFILE_REASONS: Readonly<Record<string, Readonly<Record<CopyLocale, string>>>> =
  {
    required: { en: 'This field is required.', vi: 'Trường này là bắt buộc.' },
    invalid: { en: 'This value is not valid.', vi: 'Giá trị này không hợp lệ.' },
    too_long: { en: 'The text is too long.', vi: 'Nội dung quá dài.' },
    invalid_text: {
      en: 'Remove control or hidden formatting characters.',
      vi: 'Hãy xóa ký tự điều khiển hoặc ký tự định dạng ẩn.',
    },
    secret_value_detected: {
      en: 'The text appears to contain a secret; nothing was saved.',
      vi: 'Nội dung có dấu hiệu chứa bí mật; không có gì được lưu.',
    },
    duplicate: {
      en: 'Each value can be chosen only once.',
      vi: 'Mỗi giá trị chỉ được chọn một lần.',
    },
    not_allowed_value: { en: 'This value is not allowed.', vi: 'Giá trị này không được phép.' },
    unknown_field: {
      en: 'The server does not accept one of the sent fields. Reload the page and try again.',
      vi: 'Máy chủ không chấp nhận một trường đã gửi. Hãy tải lại trang rồi thử lại.',
    },
    profile_quota_exceeded: {
      en: 'Profile limit reached. Retired profiles count toward the limit.',
      vi: 'Đã đạt giới hạn hồ sơ. Hồ sơ đã ngừng dùng vẫn được tính vào giới hạn.',
    },
  };

const UNKNOWN_REASON: Readonly<Record<CopyLocale, string>> = {
  en: 'This action could not be completed.',
  vi: 'Không thể hoàn tất thao tác này.',
};

export function reasonMessage(reason: string, locale: CopyLocale): string {
  const known = Object.hasOwn(ROLE_PROFILE_REASONS, reason) ? ROLE_PROFILE_REASONS[reason] : null;
  return (known ?? UNKNOWN_REASON)[locale];
}

export function copyLocale(localeId: string): CopyLocale {
  return localeId.startsWith('vi') ? 'vi' : 'en';
}
