// The refusal sentences of the role profile choice and the run note, part of BLOCKING_TEXT.
import type { Localized } from './generation-messages';
import type { BlockingKind } from './generation-models';

export const SELECTION_TEXT = {
  profile_invalid: {
    vi: 'Lựa chọn hồ sơ vai trò không hợp lệ; hãy chọn lại.',
    en: 'The role profile selection is not valid; choose it again.',
  },
  profile_secret: {
    vi: 'Nội dung hồ sơ vai trò chứa giá trị giống bí mật; hãy sửa hồ sơ hoặc chọn hồ sơ khác.',
    en: 'The role profile text holds a secret-shaped value; edit the profile or choose another.',
  },
  profile_redaction: {
    vi: 'Không thể che an toàn nội dung hồ sơ vai trò nên không gửi; hãy sửa hồ sơ hoặc chọn hồ sơ khác.',
    en: 'The role profile text could not be redacted safely, so nothing was sent; edit the profile or choose another.',
  },
  note_too_long: {
    vi: 'Ghi chú cho lượt chạy dài hơn 500 ký tự; hãy rút ngắn.',
    en: 'The run note is longer than 500 characters; shorten it.',
  },
  note_invalid_text: {
    vi: 'Ghi chú cho lượt chạy có ký tự điều khiển hoặc định dạng không được phép; hãy bỏ chúng.',
    en: 'The run note holds control or format characters that are not allowed; remove them.',
  },
  note_secret: {
    vi: 'Ghi chú cho lượt chạy chứa giá trị giống bí mật; hãy xoá giá trị đó.',
    en: 'The run note holds a secret-shaped value; remove it.',
  },
  note_redaction: {
    vi: 'Không thể che an toàn ghi chú cho lượt chạy nên không gửi; hãy viết lại ghi chú.',
    en: 'The run note could not be redacted safely, so nothing was sent; rewrite the note.',
  },
  note_not_supported: {
    vi: 'Yêu cầu này không nhận ghi chú cho lượt chạy; hãy xoá ghi chú.',
    en: 'This request takes no run note; clear the note.',
  },
} satisfies Partial<Record<BlockingKind, Localized>>;
