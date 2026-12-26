// The refusals about the saved requirements chosen for a run.
import type { Localized } from './generation-messages';
import type { BlockingKind } from './generation-models';

type RequirementBlockingKind = Extract<
  BlockingKind,
  | 'requirement_not_found'
  | 'requirements_required'
  | 'requirements_too_many'
  | 'requirements_duplicate'
  | 'mixed_sources'
>;

export const REQUIREMENT_TEXT: Readonly<Record<RequirementBlockingKind, Localized>> = {
  requirement_not_found: {
    vi: 'Một yêu cầu đã chọn không còn hoặc không đọc được. Hãy bỏ yêu cầu đó rồi chọn lại.',
    en: 'A chosen requirement no longer exists or cannot be read. Remove it and choose again.',
  },
  requirements_required: {
    vi: 'Chọn ít nhất một yêu cầu đã lưu.',
    en: 'Choose at least one saved requirement.',
  },
  requirements_too_many: {
    vi: 'Chỉ có thể chọn tối đa 20 yêu cầu đã lưu.',
    en: 'At most 20 saved requirements may be chosen.',
  },
  requirements_duplicate: {
    vi: 'Một yêu cầu được chọn hai lần. Hãy bỏ bớt một lần.',
    en: 'The same requirement was chosen twice. Remove one.',
  },
  mixed_sources: {
    vi: 'Không thể dùng chung các nguồn này trong một lượt chạy. Hãy chỉ giữ một loại nguồn.',
    en: 'These sources cannot be combined in one run. Keep one kind of source.',
  },
};
