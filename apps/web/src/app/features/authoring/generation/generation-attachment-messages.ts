// The sentences of the requirement attachment, keyed by the machine code or state they explain.
// They live here, not in a template, because a code holds underscores and the catalogue ids
// cannot. A code with no line is still shown as the server sent it, with the unknown-code line.
import { authoringIntakeText } from '../authoring-intake-messages';
import type { AttachmentPhase, AttachmentReason } from './generation-attachment-models';
import type { GenerationLocale, Localized } from './generation-messages';

export const ATTACHMENT_REASON_TEXT: Readonly<Record<AttachmentReason, Localized>> = {
  empty_file: {
    vi: 'Tệp trống; hãy chọn tệp khác.',
    en: 'The file is empty; choose another file.',
  },
  oversized: {
    vi: 'Tệp vượt giới hạn được máy chủ cung cấp.',
    en: 'The attachment exceeds the server-supplied limit.',
  },
  unsupported_type: {
    vi: 'Loại tệp này không được hỗ trợ.',
    en: 'This attachment type is not supported.',
  },
  kind_disabled: {
    vi: 'Loại tệp này đang bị tắt nên không thể tải lên.',
    en: 'This kind of attachment is turned off and cannot be uploaded.',
  },
  quota: {
    vi: 'Đã hết hạn mức lưu trữ nên không thể tải tệp lên.',
    en: 'The storage quota is used up, so the file cannot be uploaded.',
  },
  denied: {
    vi: 'Bạn không có quyền tải tệp lên cho dự án này.',
    en: 'You do not have permission to upload a file to this project.',
  },
  rate_limited: {
    vi: 'Có quá nhiều yêu cầu. Hãy chờ rồi thử lại.',
    en: 'There are too many requests. Wait, then try again.',
  },
  request_refused: {
    vi: 'Máy chủ từ chối yêu cầu tải tệp.',
    en: 'The server refused the upload request.',
  },
  read_failed: {
    vi: 'Không đọc được tệp. Hãy thử lại hoặc chọn lại tệp.',
    en: 'The file could not be read. Try again or choose it again.',
  },
  api_failed: {
    vi: 'Không liên lạc được với máy chủ. Hãy thử lại.',
    en: 'The server could not be reached. Try again.',
  },
  storage_blocked: {
    vi: 'Tải lên thất bại: trình duyệt không gửi được tệp tới kho lưu trữ do mạng hoặc chính sách bảo mật.',
    en: 'Upload failed: the browser could not send the file to storage because the network or a security policy blocked it.',
  },
  storage_refused: {
    vi: 'Tải lên thất bại: kho lưu trữ từ chối tệp.',
    en: 'Upload failed: storage refused the file.',
  },
  storage_stalled: {
    vi: 'Tải lên thất bại: việc truyền tệp đã ngừng tiến triển hoặc kéo dài quá lâu.',
    en: 'Upload failed: the transfer stopped making progress or took too long.',
  },
  scan_delayed: {
    vi: 'Việc kiểm tra tệp đang lâu hơn bình thường.',
    en: 'Checking the file is taking longer than usual.',
  },
  rejected: {
    vi: 'Tệp bị từ chối; hãy xem lý do và chọn tệp khác.',
    en: 'The attachment was rejected; inspect the reason and choose another file.',
  },
};

/** `failure_code` of a rejected upload. */
const UPLOAD_FAILURE_TEXT: Readonly<Record<string, Localized>> = {
  size_mismatch: {
    vi: 'Kích thước tệp nhận được không khớp với tệp đã chọn.',
    en: 'The received size does not match the selected file.',
  },
  checksum_mismatch: {
    vi: 'Nội dung nhận được không khớp với tệp đã chọn.',
    en: 'The received content does not match the selected file.',
  },
  media_type_mismatch: {
    vi: 'Nội dung tệp không khớp với định dạng đã khai báo.',
    en: 'The file content does not match its declared type.',
  },
  too_large: {
    vi: 'Tệp lớn hơn kích thước cho phép.',
    en: 'The file is larger than the allowed size.',
  },
  object_missing: {
    vi: 'Kho lưu trữ không có tệp đã gửi.',
    en: 'Storage does not hold the sent file.',
  },
  upload_expired: {
    vi: 'Thời hạn tải lên đã hết.',
    en: 'The time allowed for this upload ran out.',
  },
  secret_rejected: {
    vi: 'Tệp có vẻ chứa thông tin bí mật.',
    en: 'The file appears to contain a secret.',
  },
};

const UNKNOWN_CODE_TEXT: Localized = {
  vi: 'Máy chủ trả về mã chưa được nhận diện; hãy giữ mã này khi liên hệ hỗ trợ.',
  en: 'The server returned an unrecognized code; retain this code when contacting support.',
};

export function uploadFailureText(code: string, locale: GenerationLocale): string {
  return (UPLOAD_FAILURE_TEXT[code] ?? UNKNOWN_CODE_TEXT)[locale];
}

/** The sentence under an extraction failure code. */
export function extractionFailureText(code: string, locale: GenerationLocale): string {
  return authoringIntakeText(code, locale) ?? UNKNOWN_CODE_TEXT[locale];
}

type BusyPhase = Exclude<AttachmentPhase, 'empty' | 'ready' | 'failed'>;

export const ATTACHMENT_PHASE_TEXT: Readonly<Record<BusyPhase, Localized>> = {
  preparing: { vi: 'Đang chuẩn bị tệp.', en: 'Preparing the file.' },
  uploading: { vi: 'Đang tải tệp lên.', en: 'Uploading the file.' },
  completing: { vi: 'Đang xác nhận tệp đã tải lên.', en: 'Confirming the uploaded file.' },
  scanning: {
    vi: 'Đang kiểm tra tệp; chưa thể dùng cho AI.',
    en: 'The attachment is being scanned and cannot yet be used for AI.',
  },
  cancelling: { vi: 'Đang hủy tải lên.', en: 'Cancelling the upload.' },
};

export interface AttachmentNews {
  readonly phase: AttachmentPhase;
  readonly reason: AttachmentReason | null;
  readonly image: boolean;
  readonly recordFailed: boolean;
  readonly extractionFailed: boolean;
  readonly dropped: 'cancelled' | 'removed' | null;
}

/** The one line a screen reader hears when the attachment changes step; empty for no news. */
export function attachmentAnnouncement(news: AttachmentNews, locale: GenerationLocale): string {
  const { phase, reason } = news;
  if (phase === 'empty') {
    return news.dropped === null ? '' : ATTACHMENT_NOTE_TEXT[news.dropped][locale];
  }
  if (phase === 'failed') return reason === null ? '' : ATTACHMENT_REASON_TEXT[reason][locale];
  if (phase !== 'ready') return ATTACHMENT_PHASE_TEXT[phase][locale];
  if (news.extractionFailed) return ATTACHMENT_NOTE_TEXT.extractionFailed[locale];
  if (news.image && news.recordFailed) return ATTACHMENT_NOTE_TEXT.recordFailed[locale];
  return ATTACHMENT_NOTE_TEXT[news.image ? 'imageReady' : 'documentReady'][locale];
}

export const ATTACHMENT_NOTE_TEXT = {
  documentReady: {
    vi: 'Tài liệu đã sẵn sàng. AI đọc văn bản trích xuất từ tài liệu này; văn bản đã nhập không được gửi.',
    en: 'The document is ready. AI reads the text extracted from it; the typed text is not sent.',
  },
  imageReady: {
    vi: 'Ảnh đã sẵn sàng. Ảnh được lưu để mọi người xem và không được gửi cho mô hình AI.',
    en: 'The image is ready. It is stored for people and is not sent to the AI model.',
  },
  recording: { vi: 'Đang ghi nhận ảnh tham chiếu.', en: 'Recording the reference image.' },
  recordFailed: {
    vi: 'Chưa ghi nhận được ảnh tham chiếu.',
    en: 'The reference image could not be recorded.',
  },
  extractionFailed: {
    vi: 'Không trích xuất được văn bản; xem mã lý do bên dưới.',
    en: 'Text extraction failed; inspect the reason code below.',
  },
  cancelled: { vi: 'Đã hủy việc tải lên.', en: 'The upload was cancelled.' },
  removed: { vi: 'Đã gỡ tệp.', en: 'The file was removed.' },
  notReady: {
    vi: 'Tệp chưa sẵn sàng. Hãy thử lại hoặc gỡ tệp.',
    en: 'The file is not ready. Try again or remove it.',
  },
  unusable: {
    vi: 'Không thể dùng tệp này. Hãy gỡ tệp hoặc chọn tệp khác.',
    en: 'This file cannot be used. Remove it or choose another file.',
  },
  otherNode: {
    vi: 'Tệp này đã được ghi nhận dưới một nút tính năng khác. Chọn lại nút đó, hoặc tải tệp lên lại.',
    en: 'This file is recorded under another feature node. Choose that node again, or upload the file again.',
  },
} as const satisfies Readonly<Record<string, Localized>>;
