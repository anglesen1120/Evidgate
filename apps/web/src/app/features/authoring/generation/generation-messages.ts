// The vi + en copy of the generation flow: outcome codes, blocking states, announcements and
// the labels the region renders beside a machine code. One line per code per locale, so a
// missing language is a type error. Intake request reasons and extraction codes reuse
// `features/authoring/authoring-intake-messages.ts`.
import type { GenerationDetailDto } from '@evidgate/sdk';

import { AUTHORING_INTAKE_TEXT } from '../authoring-intake-messages';
import type { BlockingKind } from './generation-models';
import { REQUIREMENT_TEXT } from './generation-requirement-messages';
import { SELECTION_TEXT } from './generation-selection-messages';

export type GenerationLocale = 'vi' | 'en';

/** One localized sentence per locale. */
export type Localized = Readonly<Record<GenerationLocale, string>>;

/** The design copy of a server-null code. */
export const UNAVAILABLE_TEXT: Localized = {
  vi: 'Không có dữ liệu',
  en: 'Unavailable',
};

/** The generic sentence an unrecognized outcome code is shown beside. */
export const UNKNOWN_OUTCOME_TEXT: Localized = {
  vi: 'Máy chủ trả về mã chưa được nhận diện; hãy giữ mã này khi liên hệ hỗ trợ.',
  en: 'The server returned an unrecognized code; retain this code when contacting support.',
};

/** One sentence per outcome code the contract names; `schema_violation` shares the schema row. */
export const OUTCOME_TEXT: Readonly<Record<string, Localized>> = {
  ok: {
    vi: 'Lần gọi AI hoàn tất thành công; kết quả vẫn cần được xem xét.',
    en: 'The AI call completed successfully; its output still requires review.',
  },
  timeout: {
    vi: 'Lần gọi AI đã hết thời gian chờ.',
    en: 'The AI call timed out.',
  },
  llm_schema_violation: {
    vi: 'Kết quả AI không đúng cấu trúc bắt buộc.',
    en: 'AI output did not match the required schema.',
  },
  budget_exceeded: {
    vi: 'Lần gọi AI bị chặn do vượt ngân sách được áp dụng.',
    en: 'The AI call was blocked by the applicable budget limit.',
  },
  error: {
    vi: 'Lần gọi AI không thành công do lỗi được máy chủ ghi nhận.',
    en: 'The AI call failed with the error recorded by the server.',
  },
  blocked_no_optin: {
    vi: 'Lần gọi AI bị chặn vì chưa có chấp thuận sử dụng AI.',
    en: 'The AI call was blocked because AI opt-in was absent.',
  },
  blocked_leak: {
    vi: 'Lần gọi AI bị chặn do kiểm tra dữ liệu nhạy cảm.',
    en: 'The AI call was blocked by the sensitive-data check.',
  },
  cache_hit: {
    vi: 'Kết quả đã xác thực được dùng lại với chi phí 0 tín dụng AI và vẫn cần xem xét.',
    en: 'Validated output was reused at a cost of 0 AI credits and still requires review.',
  },
  blocked_kill_switch: {
    vi: 'Yêu cầu tạo bị chặn vì dịch vụ AI đã bị tắt trước lần gọi.',
    en: 'Generation was blocked because AI service was disabled before the call.',
  },
  canceled: {
    vi: 'Yêu cầu tạo đã bị hủy và không tự khởi động lại.',
    en: 'Generation was canceled and will not restart automatically.',
  },
};

/** The sentence of one outcome code; null is "Unavailable" and an unknown token is generic. */
export function outcomeText(code: string | null | undefined, locale: GenerationLocale): string {
  if (code === null || code === undefined) return UNAVAILABLE_TEXT[locale];
  return OUTCOME_TEXT[code]?.[locale] ?? UNKNOWN_OUTCOME_TEXT[locale];
}

/** True for a code this build has a copy row for (not the generic unknown sentence). */
export function isKnownOutcomeCode(code: string | null | undefined): boolean {
  return code !== null && code !== undefined && Object.hasOwn(OUTCOME_TEXT, code);
}

/** One sentence per run `error.code` the server records; a gateway reason stays generic. */
export const RUN_ERROR_TEXT: Readonly<Record<string, Localized>> = {
  llm_timeout: {
    vi: 'Nhà cung cấp AI không trả lời trong thời gian cho phép.',
    en: 'The AI provider did not answer within the time allowed.',
  },
  llm_provider_error: {
    vi: 'Nhà cung cấp AI trả về lỗi.',
    en: 'The AI provider returned an error.',
  },
  llm_call_failed: {
    vi: 'Không thực hiện được lần gọi AI.',
    en: 'The AI call could not be completed.',
  },
  llm_call_error: {
    vi: 'Lần gọi AI kết thúc với lỗi không xác định.',
    en: 'The AI call ended with an unspecified error.',
  },
  llm_call_missing: {
    vi: 'Không tìm thấy bản ghi của lần gọi AI.',
    en: 'No record of the AI call was found.',
  },
  generation_interrupted: {
    vi: 'Yêu cầu tạo bị gián đoạn sau khi lần gọi AI có thể đã được gửi.',
    en: 'Generation was interrupted after the AI call may have been sent.',
  },
  input_unavailable: {
    vi: 'Không còn đọc được đầu vào hoặc cấu hình mà yêu cầu này sử dụng.',
    en: 'The input or settings this request uses can no longer be read.',
  },
  input_too_large: {
    vi: 'Đầu vào cùng cấu hình vượt quá giới hạn kích thước của một lần gọi AI.',
    en: 'The input and settings together exceed the size limit of one AI call.',
  },
  stale_target: {
    vi: 'Mục cần thay thế đã thay đổi trong lúc chạy; không có bản nháp nào được ghi.',
    en: 'The row to replace changed while the run was in progress; no draft was written.',
  },
  draft_write_failed: {
    vi: 'Không ghi được bản nháp; không có bản nháp nào được tạo.',
    en: 'The drafts could not be written; no draft was created.',
  },
  unavailable: {
    vi: 'Máy chủ tạm thời không ghi được kết quả.',
    en: 'The server was temporarily unable to store the result.',
  },
  llm_schema_violation: {
    vi: 'Kết quả AI không đúng cấu trúc bắt buộc nên không có bản nháp nào được tạo.',
    en: 'AI output did not match the required schema, so no draft was created.',
  },
  healing_unavailable: {
    vi: 'Tính năng AI không khả dụng cho dự án này tại thời điểm chạy.',
    en: 'AI processing was not available for this project when it ran.',
  },
  ai_credit_exhausted: {
    vi: 'Tổ chức không đủ tín dụng AI cho lần gọi này.',
    en: 'The organization did not have enough AI credits for this call.',
  },
  budget_exceeded: {
    vi: 'Lần gọi AI vượt ngân sách được áp dụng.',
    en: 'The AI call exceeded the applicable budget.',
  },
  ai_spend_cap_reached: {
    vi: 'Đã chạm trần chi tiêu AI trong ngày của nền tảng.',
    en: 'The platform’s daily AI spend ceiling has been reached.',
  },
  ai_model_not_supported: {
    vi: 'Mô hình AI của yêu cầu này không còn được hỗ trợ; hãy tạo yêu cầu mới.',
    en: 'The AI model of this request is no longer supported; start a new request.',
  },
};

/** The sentence of one run error code; an unknown token is generic. */
export function runErrorText(code: string, locale: GenerationLocale): string {
  return RUN_ERROR_TEXT[code]?.[locale] ?? UNKNOWN_OUTCOME_TEXT[locale];
}

/** One line per blocking state, with the action the design copy names in every state. */
export const BLOCKING_TEXT: Readonly<Record<BlockingKind, Localized>> = {
  missing_generate_permission: {
    vi: 'Bạn không có quyền tạo bằng AI; vẫn có thể soạn thủ công.',
    en: 'You do not have permission to generate with AI; manual authoring remains available.',
  },
  missing_write_permission: {
    vi: 'Bạn không có quyền áp dụng kết quả; kết quả vẫn có thể xem.',
    en: 'You do not have permission to accept results; the output remains readable.',
  },
  narrow_read_only: {
    vi: 'Chế độ này chỉ để đọc. Mở màn hình rộng hơn để chỉnh sửa hoặc áp dụng thay đổi.',
    en: 'This view is read-only. Open a wider screen to edit or apply changes.',
  },
  empty_requirement: {
    vi: 'Thêm văn bản yêu cầu, tài liệu DOCX/PDF hoặc yêu cầu đã lưu.',
    en: 'Add requirement text, a DOCX/PDF document or a saved requirement.',
  },
  ...REQUIREMENT_TEXT,
  attachment_pending: {
    vi: 'Tệp đính kèm chưa sẵn sàng. Chờ tải lên và kiểm tra xong, hoặc gỡ tệp.',
    en: 'The attachment is not ready yet. Wait for the upload and check to finish, or remove it.',
  },
  missing_feature_node: {
    vi: 'Chọn một nút tính năng trước khi ước tính.',
    en: 'Choose a feature node before estimating.',
  },
  items_required: {
    vi: 'Chọn ít nhất một mục danh mục kiểm tra đang hiệu lực.',
    en: 'Select at least one active checklist item.',
  },
  items_too_many: {
    vi: 'Chỉ có thể chọn tối đa 10 mục danh mục kiểm tra.',
    en: 'At most 10 checklist items may be selected.',
  },
  items_duplicate: {
    vi: 'Các mục đã chọn bị trùng; hãy chọn lại.',
    en: 'The selected items are duplicated; choose them again.',
  },
  item_not_found: {
    vi: 'Một mục danh mục kiểm tra đã chọn không còn tồn tại.',
    en: 'A selected checklist item no longer exists.',
  },
  item_retired: {
    vi: 'Một mục danh mục kiểm tra đã chọn đã ngừng sử dụng.',
    en: 'A selected checklist item has been retired.',
  },
  opt_in_off: {
    vi: 'AI chưa được cho phép; soạn thủ công vẫn khả dụng.',
    en: 'AI is not opted in; manual authoring remains available.',
  },
  opt_in_pending: {
    vi: 'Yêu cầu chấp thuận sử dụng AI đang chờ xử lý; chưa thể tạo.',
    en: 'The AI opt-in request is pending; generation is not yet available.',
  },
  opt_in_unavailable: {
    vi: 'Chưa thể dùng AI trong dự án này; soạn thủ công vẫn khả dụng.',
    en: 'AI is unavailable in this project; manual authoring remains available.',
  },
  credits_exhausted: {
    vi: 'Đã hết tín dụng AI; không gửi yêu cầu tạo.',
    en: 'AI credits are exhausted; no generation request is sent.',
  },
  rate_limited: {
    vi: 'Đã gửi quá nhiều yêu cầu trong thời gian ngắn; hãy đợi rồi thử lại.',
    en: 'Too many requests were sent in a short time; wait, then try again.',
  },
  cap_blocked: {
    vi: 'Hạn mức tín dụng AI của tổ chức đã chạm giới hạn; không gửi yêu cầu tạo.',
    en: 'The organization credit cap is reached; no generation request is sent.',
  },
  estimate_unreadable: {
    vi: 'Không đọc được ước tính; chưa thể xác nhận dùng AI.',
    en: 'The estimate cannot be read; AI confirmation is unavailable.',
  },
  cost_unavailable: {
    vi: 'Máy chủ không cung cấp chi phí tín dụng AI; chưa thể xác nhận.',
    en: 'The server did not supply an AI credit cost; confirmation is unavailable.',
  },
  balance_unavailable: {
    vi: 'Máy chủ không cung cấp số dư tín dụng AI; chưa thể xác nhận.',
    en: 'The server did not supply the AI credit balance; confirmation is unavailable.',
  },
  healing_provider_not_approved: {
    vi: 'Tổ chức chưa chấp thuận nhà cung cấp AI đã cấu hình.',
    en: 'The organization has not approved the configured AI provider.',
  },
  healing_unavailable: {
    vi: 'Tính năng AI chưa khả dụng cho dự án này.',
    en: 'AI processing is not available for this project right now.',
  },
  routing_unconfigured: {
    vi: 'Chưa cấu hình định tuyến AI nên không thể tạo.',
    en: 'AI routing is not configured, so generation cannot be queued.',
  },
  idempotency_conflict: {
    vi: 'Khóa yêu cầu này đã được dùng cho một yêu cầu khác; hãy kiểm tra đầu vào rồi ước tính lại.',
    en: 'This request key was already used for a different request; check the input and estimate again.',
  },
  gateway_unavailable: {
    vi: 'AI tạm thời không khả dụng; không tự thử lại.',
    en: 'AI is temporarily unavailable; no automatic retry occurs.',
  },
  ...SELECTION_TEXT,
  intake_rejected: {
    vi: 'Đầu vào bị từ chối; xem mã lý do bên dưới.',
    en: 'The input was rejected; inspect the reason code below.',
  },
  intake_unreadable: {
    vi: 'Chưa đọc được trạng thái đầu vào; hãy thử ước tính lại.',
    en: 'The input status could not be read; try estimating again.',
  },
  // A refused text input has its own sentence in the intake catalogue.
  empty_input: AUTHORING_INTAKE_TEXT['empty_input']!,
  invalid_text: AUTHORING_INTAKE_TEXT['invalid_text']!,
  secret_value_detected: AUTHORING_INTAKE_TEXT['secret_value_detected']!,
  size_limit_exceeded: AUTHORING_INTAKE_TEXT['size_limit_exceeded']!,
  profile_not_found: {
    vi: 'Không tìm thấy hồ sơ vai trò cho yêu cầu này.',
    en: 'No role profile was found for this request.',
  },
  profile_retired: {
    vi: 'Hồ sơ vai trò đã ngừng sử dụng.',
    en: 'The role profile has been retired.',
  },
  output_kind_not_allowed: {
    vi: 'Hồ sơ vai trò không hỗ trợ loại kết quả này.',
    en: 'The role profile does not allow this output kind.',
  },
  input_not_found: {
    vi: 'Không tìm thấy đầu vào đã liên kết.',
    en: 'The linked input was not found.',
  },
  image_input_not_supported: {
    vi: 'Không hỗ trợ tạo từ đầu vào hình ảnh.',
    en: 'Image input is not supported for generation.',
  },
  input_state_invalid: {
    vi: 'Đầu vào đã liên kết chưa sẵn sàng để tạo.',
    en: 'The linked input is not ready for generation.',
  },
  feature_node_mismatch: {
    vi: 'Nút tính năng không khớp với nút của đầu vào.',
    en: 'The feature node does not match the input’s node.',
  },
  feature_node_not_found: {
    vi: 'Không tìm thấy nút tính năng đã chọn.',
    en: 'The selected feature node was not found.',
  },
  parent_kind_invalid: {
    vi: 'Không thể gắn mục mới vào loại nút này.',
    en: 'A new item cannot be attached to this node kind.',
  },
  input_too_large: {
    vi: 'Đầu vào vượt quá giới hạn kích thước cho phép.',
    en: 'The input is larger than the allowed size.',
  },
  not_supported: {
    vi: 'Yêu cầu có một trường chưa được hỗ trợ.',
    en: 'The request contains a field that is not supported.',
  },
  not_a_draft: {
    vi: 'Một bản nháp đã chọn không còn là bản nháp; hãy tải lại rồi chọn lại.',
    en: 'A selected draft is no longer a draft; reload and select again.',
  },
  not_in_generation: {
    vi: 'Một mục đã chọn không thuộc yêu cầu tạo này; hãy tải lại rồi chọn lại.',
    en: 'A selected item does not belong to this generation; reload and select again.',
  },
  draft_edited: {
    vi: 'Bản nháp đã được chỉnh sửa; cần xác nhận thay thế trước khi tạo lại.',
    en: 'The draft was edited; replacing it needs confirmation first.',
  },
  item_has_cases: {
    vi: 'Mục đã có ca kiểm thử nên không thể thay thế.',
    en: 'The item already has test cases, so it cannot be replaced.',
  },
  mixed_kinds: {
    vi: 'Mỗi lần chạy chỉ chọn mục danh mục kiểm tra hoặc ca kiểm thử, không chọn cả hai.',
    en: 'One run takes checklist items or test cases, not both.',
  },
  language_not_enabled: {
    vi: 'Ngôn ngữ này chưa được bật trong cài đặt AI của dự án.',
    en: 'This language is not enabled in the project’s AI settings.',
  },
  manual_case_not_found: {
    vi: 'Một ca kiểm thử đã chọn không còn tồn tại.',
    en: 'A selected test case no longer exists.',
  },
  masked_value: {
    vi: 'Một mục đã chọn chứa giá trị bị che trước khi gửi nên không thể tạo lại hoặc dịch.',
    en: 'A selected row holds a value that is masked before sending, so it cannot be rebuilt or translated.',
  },
  unknown_refusal: {
    vi: 'Máy chủ từ chối yêu cầu vì một lý do chưa được nhận diện.',
    en: 'The server refused the request for an unrecognized reason.',
  },
};

/** The copy of one blocking state. */
export function blockingText(kind: BlockingKind, locale: GenerationLocale): string {
  return BLOCKING_TEXT[kind][locale];
}

/** The persistent polite status copy of the run region. */
export const RUN_TEXT = {
  stillRunning: {
    vi: 'Yêu cầu tạo vẫn đang chạy; hãy làm mới để kiểm tra lại.',
    en: 'Generation is still running; refresh to check again.',
  },
  canceled: {
    vi: 'Đã hủy yêu cầu tạo.',
    en: 'The generation request was canceled.',
  },
} as const satisfies Record<string, Localized>;

/** One live-region line per intake state. */
export const INTAKE_ANNOUNCEMENT: Readonly<Record<string, Localized>> = {
  received: {
    vi: 'Đã nhận yêu cầu đầu vào.',
    en: 'Input received.',
  },
  extracting: {
    vi: 'Đang trích xuất văn bản.',
    en: 'Extracting text.',
  },
  ready: {
    vi: 'Văn bản đầu vào đã sẵn sàng.',
    en: 'Input text is ready.',
  },
  rejected: {
    vi: 'Đầu vào bị từ chối; xem mã lý do.',
    en: 'Input rejected; inspect the reason code.',
  },
};

/** One live-region line per generation state. */
export const GENERATION_ANNOUNCEMENT: Readonly<Record<string, Localized>> = {
  queued: {
    vi: 'Yêu cầu tạo đang chờ xử lý.',
    en: 'Generation is queued.',
  },
  running: {
    vi: 'Yêu cầu tạo đang được xử lý.',
    en: 'Generation is running.',
  },
  succeeded: {
    vi: 'Đã tạo xong; kết quả đang chờ xem xét.',
    en: 'Generation completed; output awaits review.',
  },
  failed: {
    vi: 'Yêu cầu tạo không thành công; xem mã kết quả.',
    en: 'Generation failed; inspect the outcome code.',
  },
  blocked: {
    vi: 'Yêu cầu tạo bị chặn; xem mã lý do.',
    en: 'Generation was blocked; inspect the reason code.',
  },
  canceled: {
    vi: 'Đã hủy yêu cầu tạo.',
    en: 'Generation was canceled.',
  },
};

/** One live-region line per stage the contract names. */
export const STAGE_ANNOUNCEMENT: Readonly<Record<string, Localized>> = {
  queued: {
    vi: 'Giai đoạn: chờ xử lý.',
    en: 'Stage: queued.',
  },
  redact: {
    vi: 'Giai đoạn: che dữ liệu nhạy cảm.',
    en: 'Stage: redacting sensitive data.',
  },
  generate: {
    vi: 'Giai đoạn: tạo nội dung.',
    en: 'Stage: generating content.',
  },
  validate: {
    vi: 'Giai đoạn: kiểm tra cấu trúc kết quả.',
    en: 'Stage: validating output structure.',
  },
};

/** The optional expected-wait class line; the client never turns it into a countdown. */
export const ETA_ANNOUNCEMENT: Readonly<Record<string, Localized>> = {
  short: {
    vi: 'Thời gian dự kiến: ngắn.',
    en: 'Expected wait: short.',
  },
  long: {
    vi: 'Thời gian dự kiến: dài.',
    en: 'Expected wait: long.',
  },
};

/** The text of one state code, or an empty string for a state this build does not know. */
export function intakeAnnouncement(state: string, locale: GenerationLocale): string {
  return INTAKE_ANNOUNCEMENT[state]?.[locale] ?? '';
}

/** The text of one stage code, or an empty string for an unknown stage. */
export function stageAnnouncement(stage: string, locale: GenerationLocale): string {
  return STAGE_ANNOUNCEMENT[stage]?.[locale] ?? '';
}

/** The transition key of a poll: a terminal announcement combines state and outcome once. */
export function transitionKey(detail: GenerationDetailDto): string {
  return [
    detail.state,
    detail.progress.stage,
    detail.state === 'succeeded' || detail.state === 'queued' || detail.state === 'running'
      ? ''
      : (detail.outcome_code ?? ''),
  ].join('|');
}

/**
 * The localized announcement of one detail: state sentence, stage when still live, and the
 * outcome sentence once terminal with a returned code.
 */
export function generationAnnouncement(
  detail: GenerationDetailDto,
  locale: GenerationLocale,
): string {
  const state = GENERATION_ANNOUNCEMENT[detail.state]?.[locale] ?? '';
  if (detail.state === 'queued' || detail.state === 'running') {
    const stage = stageAnnouncement(detail.progress.stage, locale);
    return stage === '' ? state : `${state} ${stage}`;
  }
  const outcome = detail.outcome_code;
  if (outcome === null || outcome === undefined) return state;
  const sentence = outcomeText(outcome, locale);
  return state === '' ? sentence : `${state} ${sentence}`;
}
